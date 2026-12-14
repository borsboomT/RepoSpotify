using HarmonyLib;
using RepoSpotify.Cart;

namespace RepoSpotify.Patches
{
    [HarmonyPatch(typeof(PhysGrabCart), nameof(PhysGrabCart.Start))]
    internal static class PhysGrabCartPatch
    {
        private static void Postfix(PhysGrabCart __instance)
        {
            CartTracker.RegisterCart(__instance);
        }
    }
}
