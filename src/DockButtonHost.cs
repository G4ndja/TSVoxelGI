using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// Mounts a compact toggle icon into TaleSpire's right-side border dock (same native UIContainerContent
    /// pattern as TSTerrainGenerator), visible in GM, Player, and Spectator modes.
    /// </summary>
    internal sealed class DockButtonHost : IDisposable
    {
        private static readonly FieldInfo RightBorderField = AccessTools.Field(typeof(GUIManager), "_rightBornerContainer");
        private static readonly FieldInfo ContentContainerField = AccessTools.Field(typeof(UI_BorderContainer), "_contentContainer");
        private static readonly FieldInfo ContentIconField = AccessTools.Field(typeof(UIContainerContent), "_icon");
        private static readonly FieldInfo ContentNameField = AccessTools.Field(typeof(UIContainerContent), "_panelName");

        private readonly Action _onToggle;
        private readonly Func<bool> _isRussian;
        private readonly ManualLogSource _log;

        private Sprite _iconSprite;
        private Texture2D _iconTexture;
        private GUIManager _mountedGui;
        private UI_BorderContainer _mountedContainer;
        private GameObject _dockTriggerRoot;
        private UIContainerContent _dockContent;
        private bool _lastRussian;
        private bool _pendingToggle;
        private float _nextMountAttemptTime;
        private bool _disposed;

        public DockButtonHost(Action onToggle, Func<bool> isRussian, ManualLogSource log)
        {
            _onToggle = onToggle;
            _isRussian = isRussian;
            _log = log;
            CreateIconSprite();
        }

        public void Tick()
        {
            if (_disposed) return;

            if (_pendingToggle)
            {
                _pendingToggle = false;
                if (_mountedContainer != null)
                {
                    try { _mountedContainer.SelectPanel((GameObject)null); }
                    catch { /* ignore */ }
                }
                _onToggle?.Invoke();
            }

            if (!GUIManager.HasInstance || !GUIManager.Instance.HasInitalized)
                return;

            var gui = GUIManager.Instance;
            if (_dockTriggerRoot != null && _mountedGui == gui)
            {
                bool ru = _isRussian != null && _isRussian();
                if (ru != _lastRussian && _dockContent != null)
                {
                    _lastRussian = ru;
                    ContentNameField?.SetValue(_dockContent, ru ? "Воксельный GI" : "Voxel GI");
                    _mountedContainer?.RequestIconUpdate();
                }
                return;
            }

            if (Time.unscaledTime < _nextMountAttemptTime)
                return;

            Mount(gui);
        }

        private void Mount(GUIManager gui)
        {
            Unmount();
            try
            {
                var container = RightBorderField?.GetValue(gui) as UI_BorderContainer;
                if (container == null) return;

                var contentTransform = ContentContainerField?.GetValue(container) as Transform;
                if (contentTransform == null) return;

                _dockTriggerRoot = new GameObject("TSVoxelGI_DockTrigger", typeof(RectTransform));
                var drt = _dockTriggerRoot.GetComponent<RectTransform>();
                drt.SetParent(contentTransform, false);
                drt.SetAsLastSibling();
                drt.anchorMin = Vector2.zero;
                drt.anchorMax = Vector2.one;
                drt.offsetMin = Vector2.zero;
                drt.offsetMax = Vector2.zero;
                drt.localScale = Vector3.one;

                var content = _dockTriggerRoot.AddComponent<UIContainerContent>();
                content.GMVisable = true;
                content.PlayerVisable = true;
                content.SpectatorVisable = true;
                content.AllowedOutsideOfBoards = false;

                bool ru = _isRussian != null && _isRussian();
                _lastRussian = ru;
                ContentIconField?.SetValue(content, _iconSprite);
                ContentNameField?.SetValue(content, ru ? "Воксельный GI" : "Voxel GI");

                var relay = _dockTriggerRoot.AddComponent<GiDockTriggerRelay>();
                relay.Initialize(() => _pendingToggle = true);

                _dockTriggerRoot.SetActive(false);
                container.RequestIconUpdate();

                _dockContent = content;
                _mountedGui = gui;
                _mountedContainer = container;
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"Could not mount right-side dock button: {ex.Message}");
                Unmount();
            }
            finally
            {
                if (_dockTriggerRoot == null)
                    _nextMountAttemptTime = Time.unscaledTime + 1.0f;
            }
        }

        private void Unmount()
        {
            var prevContainer = _mountedContainer;
            if (_dockTriggerRoot != null)
            {
                _dockTriggerRoot.transform.SetParent(null, false);
                Object.Destroy(_dockTriggerRoot);
                _dockTriggerRoot = null;
                _dockContent = null;
            }
            if (prevContainer != null)
            {
                try { prevContainer.RequestIconUpdate(); }
                catch { /* ignore */ }
            }
            _mountedGui = null;
            _mountedContainer = null;
        }

        private void CreateIconSprite()
        {
            const int size = 64;
            _iconTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "TSVoxelGI_DockIcon",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var pixels = new Color32[size * size];
            var clear = new Color32(0, 0, 0, 0);
            var bg = new Color32(22, 31, 45, 240);
            var border = new Color32(106, 158, 212, 255);
            var topCol = new Color32(108, 188, 246, 255);
            var leftCol = new Color32(42, 66, 98, 255);
            var rightCol = new Color32(240, 158, 76, 255);
            var orbCore = new Color32(255, 244, 214, 255);
            var orbRim = new Color32(255, 162, 72, 255);

            for (int y = 0; y < size; ++y)
            {
                for (int x = 0; x < size; ++x)
                {
                    int idx = y * size + x;
                    if (x < 4 || x >= size - 4 || y < 4 || y >= size - 4)
                    {
                        pixels[idx] = clear;
                        continue;
                    }
                    if (x <= 5 || x >= size - 6 || y <= 5 || y >= size - 6)
                    {
                        pixels[idx] = border;
                        continue;
                    }

                    Color32 col = bg;
                    // Isometric cube centered at (32, 32)
                    float dx = x - 31.5f;
                    float dy = y - 31.5f;
                    float ax = Mathf.Abs(dx);

                    // Top diamond: y above center + slope
                    if (dy >= -0.5f && dy <= 19f - ax * 0.56f && dy >= ax * 0.56f - 0.5f && ax <= 18f)
                        col = topCol;
                    // Left face
                    else if (dx <= 0f && ax <= 18f && dy <= ax * 0.56f && dy >= ax * 0.56f - 19f)
                        col = leftCol;
                    // Right warm-lit bounce face
                    else if (dx > 0f && ax <= 18f && dy <= ax * 0.56f && dy >= ax * 0.56f - 19f)
                        col = rightCol;

                    // Center glowing GI probe orb
                    float r2 = dx * dx + dy * dy;
                    if (r2 <= 22f)
                        col = orbCore;
                    else if (r2 <= 38f)
                        col = orbRim;

                    pixels[idx] = col;
                }
            }

            _iconTexture.SetPixels32(pixels);
            _iconTexture.Apply(false, true);

            _iconSprite = Sprite.Create(_iconTexture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            _iconSprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unmount();
            if (_iconSprite != null) { Object.Destroy(_iconSprite); _iconSprite = null; }
            if (_iconTexture != null) { Object.Destroy(_iconTexture); _iconTexture = null; }
        }
    }

    internal sealed class GiDockTriggerRelay : MonoBehaviour, UIContainerContent.IOnOpen
    {
        private Action _onTriggered;
        public void Initialize(Action onTriggered) => _onTriggered = onTriggered;
        public void OnOpen() => _onTriggered?.Invoke();
    }
}
