using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using UnityEngine;

namespace RepoSpotify.Cart
{
    /// <summary>
    /// Tracks spawned PhysGrabCart instances, selects the primary cart by default,
    /// handles the host cart-switch hotkey, and syncs the active cart ViewID via Photon room properties.
    /// </summary>
    public static class CartTracker
    {
        public const string RoomCartViewIdKey = "RepoSpotify_CartViewId";

        private static readonly List<PhysGrabCart> ActiveCarts = new List<PhysGrabCart>();
        private static int _lastSyncedViewId = -1;
        private static float _nextFallbackScanTime;

        public static PhysGrabCart? TargetCart { get; private set; }

        public static void RegisterCart(PhysGrabCart cart)
        {
            if (cart == null) return;
            PruneDestroyedCarts();

            if (!ActiveCarts.Contains(cart))
            {
                ActiveCarts.Add(cart);
            }

            if (cart.GetComponent<CartLifecycleHook>() == null)
            {
                cart.gameObject.AddComponent<CartLifecycleHook>().Init(cart);
            }

            EnsureTargetCart();
        }

        public static void UnregisterCart(PhysGrabCart cart)
        {
            ActiveCarts.Remove(cart);
            if (TargetCart == cart)
            {
                TargetCart = null;
                _lastSyncedViewId = -1;
            }
            EnsureTargetCart();
        }

        public static void Clear()
        {
            ActiveCarts.Clear();
            TargetCart = null;
            _lastSyncedViewId = -1;
        }

        public static void EnsureTargetCart()
        {
            PruneDestroyedCarts();

            if (ActiveCarts.Count == 0 && Time.unscaledTime >= _nextFallbackScanTime)
            {
                _nextFallbackScanTime = Time.unscaledTime + 2.0f;
                PhysGrabCart[] found = Object.FindObjectsOfType<PhysGrabCart>();
                for (int i = 0; i < found.Length; i++)
                {
                    if (found[i] != null && !ActiveCarts.Contains(found[i]))
                    {
                        ActiveCarts.Add(found[i]);
                        if (found[i].GetComponent<CartLifecycleHook>() == null)
                        {
                            found[i].gameObject.AddComponent<CartLifecycleHook>().Init(found[i]);
                        }
                    }
                }
            }

            bool isClientOnly = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && !PhotonNetwork.IsMasterClient;
            if (isClientOnly)
            {
                SyncFromRoomProperties();
                if (TargetCart != null) return;
            }

            if (TargetCart != null) return;

            PhysGrabCart? primary = PickDefaultCart();
            if (primary != null)
            {
                SetTargetCart(primary, publishToRoom: !isClientOnly);
            }
        }

        public static void SyncFromRoomProperties()
        {
            if (!PhotonNetwork.InRoom || PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                return;
            }

            Hashtable? props = PhotonNetwork.CurrentRoom?.CustomProperties;
            if (props != null && props.TryGetValue(RoomCartViewIdKey, out object raw) && raw is int viewId && viewId > 0)
            {
                if (TargetCart != null && TargetCart.photonView != null && TargetCart.photonView.ViewID == viewId)
                {
                    return;
                }

                PhotonView? pv = PhotonView.Find(viewId);
                PhysGrabCart? syncedCart = pv != null ? pv.GetComponent<PhysGrabCart>() : null;
                if (syncedCart != null)
                {
                    _lastSyncedViewId = viewId;
                    SetTargetCart(syncedCart, publishToRoom: false);
                    return;
                }
            }

            if (TargetCart == null)
            {
                PhysGrabCart? fallback = PickDefaultCart();
                if (fallback != null)
                {
                    SetTargetCart(fallback, publishToRoom: false);
                }
            }
        }

        public static void HandleHostSwitchHotkey()
        {
            if (!SemiFunc.IsMasterClientOrSingleplayer()) return;
            PruneDestroyedCarts();
            if (ActiveCarts.Count == 0)
            {
                Plugin.Log.LogInfo("No carts are currently spawned to assign Spotify speaker to.");
                return;
            }

            PhysGrabCart? chosen = FindGrabbedOrLookedAtCart();
            if (chosen == null || chosen == TargetCart)
            {
                chosen = PickNextCart(TargetCart);
            }

            if (chosen != null)
            {
                SetTargetCart(chosen, publishToRoom: true);
                string kind = chosen.isSmallCart ? "Pocket Cart" : "Standard Cart";
                int viewId = chosen.photonView != null ? chosen.photonView.ViewID : -1;
                Plugin.Log.LogInfo($"Moved Spotify speaker to {kind} (ViewID={viewId}).");
            }
        }

        private static PhysGrabCart? FindGrabbedOrLookedAtCart()
        {
            PhysGrabber? grabber = PhysGrabber.instance;
            if (grabber != null)
            {
                if (grabber.grabbed && grabber.grabbedPhysGrabObject != null)
                {
                    PhysGrabCart? grabbedCart = grabber.grabbedPhysGrabObject.GetComponentInParent<PhysGrabCart>();
                    if (grabbedCart != null) return grabbedCart;
                }

                if (grabber.currentlyLookingAtPhysGrabObject != null)
                {
                    PhysGrabCart? lookedCart = grabber.currentlyLookingAtPhysGrabObject.GetComponentInParent<PhysGrabCart>();
                    if (lookedCart != null) return lookedCart;
                }
            }

            Camera? cam = SemiFunc.MainCamera();
            if (cam != null)
            {
                Ray ray = new Ray(cam.transform.position, cam.transform.forward);
                if (Physics.Raycast(ray, out RaycastHit hit, 8f))
                {
                    PhysGrabCart? hitCart = hit.collider.GetComponentInParent<PhysGrabCart>();
                    if (hitCart != null) return hitCart;
                }
            }

            return null;
        }

        private static PhysGrabCart? PickDefaultCart()
        {
            for (int i = 0; i < ActiveCarts.Count; i++)
            {
                PhysGrabCart c = ActiveCarts[i];
                if (c != null && !c.isSmallCart) return c;
            }
            return ActiveCarts.Count > 0 ? ActiveCarts[0] : null;
        }

        private static PhysGrabCart? PickNextCart(PhysGrabCart? current)
        {
            if (ActiveCarts.Count == 0) return null;
            if (current == null) return ActiveCarts[0];

            int idx = ActiveCarts.IndexOf(current);
            if (idx < 0) return ActiveCarts[0];
            return ActiveCarts[(idx + 1) % ActiveCarts.Count];
        }

        private static void SetTargetCart(PhysGrabCart cart, bool publishToRoom)
        {
            TargetCart = cart;

            if (publishToRoom && PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && PhotonNetwork.IsMasterClient && cart.photonView != null)
            {
                int viewId = cart.photonView.ViewID;
                if (viewId > 0 && viewId != _lastSyncedViewId)
                {
                    _lastSyncedViewId = viewId;
                    var props = new Hashtable { { RoomCartViewIdKey, viewId } };
                    PhotonNetwork.CurrentRoom?.SetCustomProperties(props);
                }
            }
        }

        private static void PruneDestroyedCarts()
        {
            for (int i = ActiveCarts.Count - 1; i >= 0; i--)
            {
                if (ActiveCarts[i] == null)
                {
                    ActiveCarts.RemoveAt(i);
                }
            }

            if (TargetCart == null)
            {
                TargetCart = null;
            }
        }
    }

    internal sealed class CartLifecycleHook : MonoBehaviour
    {
        private PhysGrabCart? _cart;

        public void Init(PhysGrabCart cart)
        {
            _cart = cart;
        }

        private void OnDestroy()
        {
            if (_cart != null)
            {
                CartTracker.UnregisterCart(_cart);
            }
        }
    }
}
