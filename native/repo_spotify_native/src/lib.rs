use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use futures_util::StreamExt;
use librespot_connect::{ConnectConfig, Spirc};
use librespot_core::authentication::Credentials;
use librespot_core::cache::Cache;
use librespot_core::config::{DeviceType, SessionConfig};
use librespot_core::session::Session;
use librespot_discovery::Discovery;
use librespot_oauth::OAuthClientBuilder;
use librespot_playback::audio_backend::{Sink, SinkResult};
use librespot_playback::config::{Bitrate, PlayerConfig, VolumeCtrl};
use librespot_playback::convert::Converter;
use librespot_playback::decoder::AudioPacket;
use librespot_playback::mixer::softmixer::SoftMixer;
use librespot_playback::mixer::{Mixer, MixerConfig};
use librespot_playback::player::Player;
use sha1::{Digest, Sha1};
use tokio::sync::watch;

const FRAME_BYTES_44K_STEREO_S16: usize = 882 * 2 * 2; // 3,528 bytes = 20 ms
const FRAME_DURATION_MS: f64 = 20.0;
const STREAMING_TIMEOUT_MS: i64 = 350;

pub type PcmCallback = extern "C" fn(data: *const u8, byte_len: i32);
pub type LogCallback = extern "C" fn(level: i32, utf8_msg: *const c_char);

struct RuntimeHandle {
    shutdown_tx: watch::Sender<bool>,
    worker: Option<JoinHandle<()>>,
}

static STATE: Mutex<Option<RuntimeHandle>> = Mutex::new(None);
static LAST_PCM_EPOCH_MS: AtomicI64 = AtomicI64::new(0);

fn now_epoch_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

fn emit_log(cb: Option<LogCallback>, level: i32, msg: &str) {
    if let Some(f) = cb {
        if let Ok(cstr) = CString::new(msg.replace('\0', " ")) {
            f(level, cstr.as_ptr());
        }
    }
}

unsafe fn read_cstr(ptr: *const c_char) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    CStr::from_ptr(ptr).to_str().ok().map(|s| s.to_owned())
}

struct CallbackSink {
    on_pcm: PcmCallback,
    shutdown: Arc<AtomicBool>,
    pending: Vec<u8>,
    pacing_anchor: Instant,
    paced_frames: u64,
    last_emit: Instant,
}

impl CallbackSink {
    fn new(on_pcm: PcmCallback, shutdown: Arc<AtomicBool>) -> Self {
        let now = Instant::now();
        Self {
            on_pcm,
            shutdown,
            pending: Vec::with_capacity(FRAME_BYTES_44K_STEREO_S16 * 2),
            pacing_anchor: now,
            paced_frames: 0,
            last_emit: now,
        }
    }

    fn reset_pacing(&mut self) {
        let now = Instant::now();
        self.pending.clear();
        self.pacing_anchor = now;
        self.paced_frames = 0;
        self.last_emit = now;
    }

    fn emit_frame(&mut self, frame: &[u8]) {
        if self.shutdown.load(Ordering::Relaxed) {
            return;
        }

        let now = Instant::now();
        if now.duration_since(self.last_emit) > Duration::from_millis(100) {
            self.pacing_anchor = now;
            self.paced_frames = 0;
        }

        LAST_PCM_EPOCH_MS.store(now_epoch_ms(), Ordering::Relaxed);
        (self.on_pcm)(frame.as_ptr(), frame.len() as i32);

        self.paced_frames += 1;
        let target_elapsed = Duration::from_secs_f64((self.paced_frames as f64) * (FRAME_DURATION_MS / 1000.0));
        let elapsed = self.pacing_anchor.elapsed();
        if target_elapsed > elapsed {
            let mut remaining = target_elapsed - elapsed;
            while remaining > Duration::from_millis(2) && !self.shutdown.load(Ordering::Relaxed) {
                thread::sleep(Duration::from_millis(1));
                let now_elapsed = self.pacing_anchor.elapsed();
                if target_elapsed <= now_elapsed {
                    break;
                }
                remaining = target_elapsed - now_elapsed;
            }
            while !self.shutdown.load(Ordering::Relaxed) && self.pacing_anchor.elapsed() < target_elapsed {
                std::hint::spin_loop();
            }
        }
        self.last_emit = Instant::now();
    }
}

impl Sink for CallbackSink {
    fn start(&mut self) -> SinkResult<()> {
        self.reset_pacing();
        Ok(())
    }

    fn stop(&mut self) -> SinkResult<()> {
        self.pending.clear();
        LAST_PCM_EPOCH_MS.store(0, Ordering::Relaxed);
        Ok(())
    }

    fn write(&mut self, packet: AudioPacket, converter: &mut Converter) -> SinkResult<()> {
        if self.shutdown.load(Ordering::Relaxed) {
            return Ok(());
        }

        match packet {
            AudioPacket::Samples(samples) => {
                let s16 = converter.f64_to_s16(&samples);
                for &sample in s16.iter() {
                    let bytes = sample.to_le_bytes();
                    self.pending.push(bytes[0]);
                    self.pending.push(bytes[1]);
                }
            }
            AudioPacket::Raw(bytes) => {
                self.pending.extend_from_slice(&bytes);
            }
        }

        while self.pending.len() >= FRAME_BYTES_44K_STEREO_S16 {
            if self.shutdown.load(Ordering::Relaxed) {
                self.pending.clear();
                break;
            }
            let chunk: Vec<u8> = self.pending.drain(..FRAME_BYTES_44K_STEREO_S16).collect();
            self.emit_frame(&chunk);
        }

        Ok(())
    }
}

struct ActiveSession {
    spirc: Spirc,
    task: tokio::task::JoinHandle<()>,
}

impl ActiveSession {
    async fn shutdown(self) {
        let _ = self.spirc.shutdown();
        let _ = tokio::time::timeout(Duration::from_secs(2), self.task).await;
    }
}

async fn start_connect_session(
    device_name: &str,
    device_id: &str,
    bitrate: Bitrate,
    initial_volume_u16: u16,
    cache: Arc<Cache>,
    creds: Credentials,
    on_pcm: PcmCallback,
    shutdown_flag: Arc<AtomicBool>,
    log_cb: Option<LogCallback>,
) -> Result<ActiveSession, String> {
    let mut session_config = SessionConfig::default();
    session_config.device_id = device_id.to_string();

    let session = Session::new(session_config, Some((*cache).clone()));

    let mixer_config = MixerConfig {
        volume_ctrl: VolumeCtrl::Log(60.0),
        ..MixerConfig::default()
    };
    let mixer: Arc<dyn Mixer> = Arc::new(
        SoftMixer::open(mixer_config).map_err(|e| format!("SoftMixer init failed: {e}"))?,
    );
    mixer.set_volume(initial_volume_u16);

    let player_config = PlayerConfig {
        bitrate,
        ..PlayerConfig::default()
    };

    let sink_shutdown = shutdown_flag.clone();
    let player = Player::new(player_config, session.clone(), mixer.get_soft_volume(), move || {
        Box::new(CallbackSink::new(on_pcm, sink_shutdown))
    });

    let connect_config = ConnectConfig {
        name: device_name.to_string(),
        device_type: DeviceType::Speaker,
        initial_volume: initial_volume_u16,
        ..ConnectConfig::default()
    };

    let (spirc, spirc_task) = Spirc::new(connect_config, session, creds, player, mixer)
        .await
        .map_err(|e| format!("Spotify Connect session failed: {e}"))?;

    let task = tokio::spawn(spirc_task);
    emit_log(
        log_cb,
        0,
        &format!("Spotify Connect device '{device_name}' authenticated and online."),
    );

    Ok(ActiveSession { spirc, task })
}

async fn run_connect_loop(
    device_name: String,
    cache_dir: Option<PathBuf>,
    bitrate: Bitrate,
    initial_volume_u16: u16,
    enable_oauth: bool,
    on_pcm: PcmCallback,
    on_log: Option<LogCallback>,
    mut shutdown_rx: watch::Receiver<bool>,
    shutdown_flag: Arc<AtomicBool>,
) {
    let mut hasher = Sha1::new();
    hasher.update(device_name.as_bytes());
    let device_id = hex::encode(hasher.finalize());
    let client_id = SessionConfig::default().client_id;

    let cache = match Cache::new(cache_dir.clone(), cache_dir, None::<PathBuf>, None) {
        Ok(c) => Arc::new(c),
        Err(e) => {
            emit_log(on_log, 1, &format!("Cache init warning (continuing without disk cache): {e}"));
            match Cache::new(None::<PathBuf>, None::<PathBuf>, None::<PathBuf>, None) {
                Ok(c) => Arc::new(c),
                Err(e2) => {
                    emit_log(on_log, 2, &format!("Fatal cache init error: {e2}"));
                    return;
                }
            }
        }
    };

    let mut discovery = match Discovery::builder(device_id.clone(), client_id.clone())
        .name(device_name.clone())
        .device_type(DeviceType::Speaker)
        .launch()
    {
        Ok(d) => {
            emit_log(
                on_log,
                0,
                &format!("Spotify Connect discovery active as '{device_name}'. Open Spotify -> Devices to cast."),
            );
            Some(d)
        }
        Err(e) => {
            emit_log(on_log, 1, &format!("Zeroconf discovery failed to start: {e}"));
            None
        }
    };

    let mut active_session: Option<ActiveSession> = None;

    if let Some(cached_creds) = cache.credentials() {
        emit_log(on_log, 0, "Found cached Spotify credentials; connecting...");
        match start_connect_session(
            &device_name,
            &device_id,
            bitrate,
            initial_volume_u16,
            cache.clone(),
            cached_creds,
            on_pcm,
            shutdown_flag.clone(),
            on_log,
        )
        .await
        {
            Ok(s) => active_session = Some(s),
            Err(e) => emit_log(on_log, 1, &format!("Cached login failed ({e}); waiting for Zeroconf/OAuth.")),
        }
    }

    let (oauth_tx, mut oauth_rx) = tokio::sync::mpsc::unbounded_channel::<Credentials>();
    if enable_oauth && active_session.is_none() {
        let oauth_client_id = client_id.clone();
        let oauth_log = on_log;
        thread::spawn(move || {
            emit_log(oauth_log, 0, "Starting interactive Spotify OAuth login in your browser...");
            match OAuthClientBuilder::new(
                &oauth_client_id,
                "http://127.0.0.1:8898/login",
                vec!["streaming"],
            )
            .open_in_browser()
            .with_custom_message("RepoSpotify connected! You can close this tab and return to R.E.P.O.")
            .build()
            {
                Ok(client) => match client.get_access_token() {
                    Ok(token) => {
                        let _ = oauth_tx.send(Credentials::with_access_token(token.access_token));
                    }
                    Err(e) => emit_log(oauth_log, 2, &format!("Spotify OAuth failed: {e}")),
                },
                Err(e) => emit_log(oauth_log, 2, &format!("Spotify OAuth setup error: {e}")),
            }
        });
    }

    loop {
        tokio::select! {
            _ = shutdown_rx.changed() => {
                if *shutdown_rx.borrow() {
                    break;
                }
            }
            maybe_creds = async {
                match discovery.as_mut() {
                    Some(d) => d.next().await,
                    None => std::future::pending::<Option<Credentials>>().await,
                }
            } => {
                match maybe_creds {
                    Some(creds) => {
                        emit_log(on_log, 0, "Received Spotify Connect pairing from Spotify app.");
                        cache.save_credentials(&creds);
                        if let Some(prev) = active_session.take() {
                            prev.shutdown().await;
                        }
                        match start_connect_session(
                            &device_name,
                            &device_id,
                            bitrate,
                            initial_volume_u16,
                            cache.clone(),
                            creds,
                            on_pcm,
                            shutdown_flag.clone(),
                            on_log,
                        ).await {
                            Ok(s) => active_session = Some(s),
                            Err(e) => emit_log(on_log, 2, &e),
                        }
                    }
                    None => {
                        emit_log(on_log, 1, "Spotify Zeroconf discovery stream ended.");
                        discovery = None;
                    }
                }
            }
            Some(oauth_creds) = oauth_rx.recv() => {
                cache.save_credentials(&oauth_creds);
                if let Some(prev) = active_session.take() {
                    prev.shutdown().await;
                }
                match start_connect_session(
                    &device_name,
                    &device_id,
                    bitrate,
                    initial_volume_u16,
                    cache.clone(),
                    oauth_creds,
                    on_pcm,
                    shutdown_flag.clone(),
                    on_log,
                ).await {
                    Ok(s) => active_session = Some(s),
                    Err(e) => emit_log(on_log, 2, &e),
                }
            }
        }
    }

    if let Some(session) = active_session.take() {
        session.shutdown().await;
    }
    if let Some(disc) = discovery.take() {
        disc.shutdown().await;
    }
    LAST_PCM_EPOCH_MS.store(0, Ordering::Relaxed);
}

fn stop_internal() {
    let handle = match STATE.lock() {
        Ok(mut guard) => guard.take(),
        Err(poisoned) => poisoned.into_inner().take(),
    };

    if let Some(mut h) = handle {
        let _ = h.shutdown_tx.send(true);
        if let Some(worker) = h.worker.take() {
            let _ = worker.join();
        }
    }
    LAST_PCM_EPOCH_MS.store(0, Ordering::Relaxed);
}

#[no_mangle]
pub extern "C" fn repospotify_start(
    device_name_utf8: *const c_char,
    cache_dir_utf8: *const c_char,
    bitrate: i32,
    initial_volume: i32,
    enable_oauth: i32,
    on_pcm: Option<PcmCallback>,
    on_log: Option<LogCallback>,
) -> i32 {
    let result = std::panic::catch_unwind(|| {
        let Some(pcm_cb) = on_pcm else {
            emit_log(on_log, 2, "repospotify_start called without PCM callback.");
            return -1;
        };

        stop_internal();

        let device_name = unsafe { read_cstr(device_name_utf8) }
            .filter(|s| !s.trim().is_empty())
            .unwrap_or_else(|| "R.E.P.O. Cart".to_string());

        let cache_dir = unsafe { read_cstr(cache_dir_utf8) }
            .filter(|s| !s.trim().is_empty())
            .map(PathBuf::from);

        let parsed_bitrate = match bitrate {
            96 => Bitrate::Bitrate96,
            320 => Bitrate::Bitrate320,
            _ => Bitrate::Bitrate160,
        };

        let clamped_vol = initial_volume.clamp(0, 100) as u32;
        let initial_volume_u16 = ((clamped_vol * (u16::MAX as u32)) / 100) as u16;
        let oauth_enabled = enable_oauth != 0;

        let (shutdown_tx, shutdown_rx) = watch::channel(false);
        let shutdown_flag = Arc::new(AtomicBool::new(false));
        let sink_shutdown = shutdown_flag.clone();
        let mut watch_flag_rx = shutdown_tx.subscribe();

        let worker = thread::Builder::new()
            .name("repospotify-connect".to_string())
            .spawn(move || {
                let rt = match tokio::runtime::Builder::new_multi_thread()
                    .worker_threads(2)
                    .enable_all()
                    .build()
                {
                    Ok(rt) => rt,
                    Err(e) => {
                        emit_log(on_log, 2, &format!("Failed to build Tokio runtime: {e}"));
                        return;
                    }
                };

                rt.block_on(async move {
                    let flag_updater = tokio::spawn(async move {
                        while watch_flag_rx.changed().await.is_ok() {
                            if *watch_flag_rx.borrow() {
                                sink_shutdown.store(true, Ordering::Relaxed);
                                break;
                            }
                        }
                    });

                    run_connect_loop(
                        device_name,
                        cache_dir,
                        parsed_bitrate,
                        initial_volume_u16,
                        oauth_enabled,
                        pcm_cb,
                        on_log,
                        shutdown_rx,
                        shutdown_flag,
                    )
                    .await;

                    flag_updater.abort();
                });
            });

        match worker {
            Ok(handle) => {
                let mut guard = match STATE.lock() {
                    Ok(g) => g,
                    Err(p) => p.into_inner(),
                };
                *guard = Some(RuntimeHandle {
                    shutdown_tx,
                    worker: Some(handle),
                });
                0
            }
            Err(e) => {
                emit_log(on_log, 2, &format!("Failed to spawn worker thread: {e}"));
                -2
            }
        }
    });

    result.unwrap_or(-99)
}

#[no_mangle]
pub extern "C" fn repospotify_stop() {
    let _ = std::panic::catch_unwind(stop_internal);
}

#[no_mangle]
pub extern "C" fn repospotify_is_streaming() -> i32 {
    std::panic::catch_unwind(|| {
        let last = LAST_PCM_EPOCH_MS.load(Ordering::Relaxed);
        if last == 0 {
            return 0;
        }
        let age = now_epoch_ms().saturating_sub(last);
        if age <= STREAMING_TIMEOUT_MS { 1 } else { 0 }
    })
    .unwrap_or(0)
}
