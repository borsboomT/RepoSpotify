using System;
using HarmonyLib;
using Photon.Voice.PUN;
using Photon.Voice.Unity;
using RepoSpotify.Cart;
using RepoSpotify.Network;

namespace RepoSpotify.Patches
{
    [HarmonyPatch(typeof(PunVoiceClient), "InstantiateSpeakerForRemoteVoice")]
    internal static class PunVoiceClientPatch
    {
        private static bool Prefix(int playerId, byte voiceId, object? userData, ref Speaker? __result)
        {
            if (userData is string tag && tag == CartVoiceNetwork.CartVoiceUserData)
            {
                Speaker? speaker = CartAudioRig.Instance?.PrepareRemoteSpeaker();
                if (speaker != null)
                {
                    __result = speaker;
                    Plugin.Log.LogInfo($"Linked remote Spotify cart stream (playerId={playerId}, voiceId={voiceId}) to CartAudioRig speaker.");
                    return false;
                }
            }

            return true;
        }
    }
}
