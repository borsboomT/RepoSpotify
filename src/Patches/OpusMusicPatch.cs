using HarmonyLib;
using POpusCodec;
using POpusCodec.Enums;
using RepoSpotify.Network;

namespace RepoSpotify.Patches
{
    /// <summary>
    /// Photon Voice 2 hardcodes OpusApplicationType.Voip inside OpusCodec.Encoder, which applies
    /// aggressive speech filtering and destroys music fidelity. This scoped patch switches ONLY
    /// RepoSpotify's cart recorder encoder to OpusApplicationType.Audio + Fullband Music mode.
    /// </summary>
    [HarmonyPatch(
        typeof(OpusEncoder),
        MethodType.Constructor,
        typeof(SamplingRate),
        typeof(Channels),
        typeof(int),
        typeof(OpusApplicationType),
        typeof(Delay))]
    internal static class OpusMusicPatch
    {
        private static void Prefix(ref OpusApplicationType applicationType)
        {
            if (CartVoiceNetwork.IsConfiguringMusicEncoder)
            {
                applicationType = OpusApplicationType.Audio;
            }
        }

        private static void Postfix(OpusEncoder __instance)
        {
            if (!CartVoiceNetwork.IsConfiguringMusicEncoder) return;

            __instance.SignalHint = SignalHint.Music;
            __instance.MaxBandwidth = Bandwidth.Fullband;
            __instance.Complexity = Complexity.Complexity10;
            __instance.UseUnconstrainedVBR = true;
            __instance.DtxEnabled = false;
            __instance.UseInbandFEC = false;

            Plugin.Log.LogInfo(
                $"Configured cart Opus encoder for fullband music mode (bitrate={__instance.Bitrate}, bandwidth={__instance.MaxBandwidth}, signal={__instance.SignalHint}).");
        }
    }
}
