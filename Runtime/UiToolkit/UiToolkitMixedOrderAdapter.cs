namespace UniGame.UiSystem.Runtime.UiToolkit
{
#if !UNITY_6000_5_OR_NEWER
    using System.Collections.Generic;
#endif
    using Cysharp.Threading.Tasks;
    using UnityEngine;
    using UnityEngine.UIElements;
    using UniModules.UniGame.UiSystem.Runtime;
    using UniGame.UiSystem.Runtime.WindowStackControllers;
#if UNITY_6000_5_OR_NEWER
    using PanelHost = UnityEngine.UIElements.PanelRenderer;
#else
    using PanelHost = UnityEngine.UIElements.UIDocument;
#endif

    /// <summary>
    /// Applies one ViewSystem stack position to a UI Toolkit host. Each host
    /// receives a runtime PanelSettings instance,
    /// while the configured source asset is restored when the adapter is released.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UiToolkitMixedOrderAdapter : MonoBehaviour
    {
        internal const int LayerCapacity = 100;

        [SerializeField] private int orderStep = 10;

        private PanelHost _panelHost;
        private PanelSettings _sourcePanel;
        private PanelSettings _runtimePanel;
        private PanelHost _pendingReleaseHost;
        private PanelSettings _pendingReleaseRuntimePanel;
        private PanelSettings _pendingReleaseSourcePanel;
        private int _releaseVersion;
        private Canvas _canvas;
        private CanvasGroup _canvasGroup;
        private bool _addedCanvasGroup;
        private bool _sourceCanvasGroupInteractable;
        private bool _sourceCanvasGroupBlocksRaycasts;
        private int _sourceCanvasOrder;
        private bool _sourceOverrideSorting;
#if UNITY_6000_5_OR_NEWER
        private int _sourceRendererOrder;
#else
        private float _sourceRendererOrder;
#endif
        private bool _sourceRendererSortingCaptured;
        private int? _requestedOrder;
        private bool _hasExternalPlacement;
        private bool _acceptsInput;
        private ViewType _layerType;
        private int? _layerBaseOrder;
#if !UNITY_6000_5_OR_NEWER
        private readonly Dictionary<UIDocument, PanelSettings> _nestedPanelSources = new();
#endif

        public int CurrentStackIndex { get; private set; } = -1;

        public event System.Action RequestedOrderChanged;

        /// <summary>Overrides the stack order with an explicit request order.</summary>
        public void SetRequestedOrder(int order, ViewType layerType = ViewType.None)
        {
            if (_requestedOrder == order) return;
            var previousOrder = _requestedOrder;
            _requestedOrder = order;
            try
            {
                ApplyCurrent(CurrentStackIndex < 0 ? 0 : CurrentStackIndex,
                    CurrentStackIndex < 0 || _acceptsInput,
                    CurrentStackIndex < 0 ? layerType : _layerType);
            }
            catch
            {
                _requestedOrder = previousOrder;
                throw;
            }
            RequestedOrderChanged?.Invoke();
        }

        /// <summary>Removes the request override while preserving an active stack placement.</summary>
        public void ClearRequestedOrder()
        {
            if (!_requestedOrder.HasValue) return;
            _requestedOrder = null;
            if (_hasExternalPlacement)
                ApplyCurrent(CurrentStackIndex, _acceptsInput, _layerType);
            else
                Release();
            RequestedOrderChanged?.Invoke();
        }

        internal int CalculateSortingOrder(int stackIndex, ViewType layerType, int? layerBaseOrder = null)
        {
            var layered = HasLayerRange(layerType);
            if (layered && (stackIndex < 0 || stackIndex >= LayerCapacity))
                throw new System.ArgumentOutOfRangeException(nameof(stackIndex), stackIndex,
                    $"{layerType} supports stack indices from 0 to {LayerCapacity - 1}.");
            if (layered && _requestedOrder is < 0 or >= LayerCapacity)
                throw new System.ArgumentOutOfRangeException(nameof(_requestedOrder), _requestedOrder,
                    $"The requested {layerType} order must be between 0 and {LayerCapacity - 1}.");

            var sortingOrder = layered
                ? (long)ResolveLayerBaseOrder(layerType, layerBaseOrder) + (_requestedOrder ?? stackIndex)
                : _requestedOrder ?? (long)stackIndex * Mathf.Max(1, orderStep);
            if (sortingOrder < short.MinValue || sortingOrder > short.MaxValue)
                throw new System.ArgumentOutOfRangeException(
                    _requestedOrder.HasValue ? nameof(_requestedOrder) : nameof(stackIndex), sortingOrder,
                    $"The sorting order must be between {short.MinValue} and {short.MaxValue}.");
            return (int)sortingOrder;
        }

        public void Apply(int stackIndex, bool acceptsInput)
        {
            Apply(stackIndex, acceptsInput, ViewType.None);
        }

        public void Apply(int stackIndex, bool acceptsInput, ViewType layerType)
        {
            Apply(stackIndex, acceptsInput, layerType, null);
        }

        public void Apply(int stackIndex, bool acceptsInput, ViewType layerType, int? layerBaseOrder)
        {
            ApplyCurrent(stackIndex, acceptsInput, layerType, layerBaseOrder);
            _hasExternalPlacement = true;
        }

        private void ApplyCurrent(int stackIndex, bool acceptsInput, ViewType layerType, int? layerBaseOrder = null)
        {
            var layered = HasLayerRange(layerType);
            var resolvedBaseOrder = layered ? ResolveLayerBaseOrder(layerType, layerBaseOrder) : (int?)null;
            var sortingOrder = CalculateSortingOrder(stackIndex, layerType, resolvedBaseOrder);

            CurrentStackIndex = stackIndex;
            _acceptsInput = acceptsInput;
            _layerType = layerType;
            _layerBaseOrder = resolvedBaseOrder;
            ApplyToolkitOrder(sortingOrder, acceptsInput, layered);
            ApplyCanvasOrder(sortingOrder, acceptsInput);
        }

        internal static bool HasLayerRange(ViewType layerType) =>
            layerType is ViewType.Screen or ViewType.Window or ViewType.Overlay;

        private int ResolveLayerBaseOrder(ViewType layerType, int? layerBaseOrder)
        {
            if (layerBaseOrder.HasValue)
                return layerBaseOrder.Value;
            if (_layerBaseOrder.HasValue && _layerType == layerType)
                return _layerBaseOrder.Value;

            var layoutCanvas = GetComponentInParent<ViewSystemLayoutComponent>()?.layoutCanvas;
            if (layoutCanvas != null)
                return layoutCanvas.sortingOrder;

            throw new System.InvalidOperationException(
                $"The {layerType} view requires its layout Canvas sorting order.");
        }

        public void Release() => ReleaseInternal(allowDeferred: true);

        private void ReleaseInternal(bool allowDeferred)
        {
            var toolkitView = GetComponent<IUiToolkitView>();
            if (_panelHost != null && _runtimePanel != null && _panelHost.panelSettings == _runtimePanel)
            {
                if (allowDeferred && UiToolkitPointerDispatchGuard.ShouldDeferTeardown(toolkitView))
                {
                    toolkitView?.SetVisible(false);
                    toolkitView?.SetStackInputAllowed(false);
                    ScheduleDeferredPanelRelease(_panelHost, _runtimePanel, _sourcePanel);
                }
                else
                {
                    toolkitView?.PrepareForPanelReload();
#if !UNITY_6000_5_OR_NEWER
                    SetNestedPanels(_sourcePanel, false);
#endif
                    _panelHost.panelSettings = _sourcePanel;
#if !UNITY_6000_5_OR_NEWER
                    toolkitView?.RefreshHost();
#endif
                    if (Application.isPlaying) Destroy(_runtimePanel);
                    else DestroyImmediate(_runtimePanel);
                }
            }
            else if (_runtimePanel != null)
            {
                if (Application.isPlaying) Destroy(_runtimePanel);
                else DestroyImmediate(_runtimePanel);
            }
#if !UNITY_6000_5_OR_NEWER
            RestoreNestedPanels();
#endif
            RestoreRendererSorting();
            _runtimePanel = null;
            _sourcePanel = null;
            _panelHost = null;

            if (_canvas != null)
            {
                _canvas.overrideSorting = _sourceOverrideSorting;
                _canvas.sortingOrder = _sourceCanvasOrder;
            }
            if (_canvasGroup != null)
            {
                _canvasGroup.interactable = _sourceCanvasGroupInteractable;
                _canvasGroup.blocksRaycasts = _sourceCanvasGroupBlocksRaycasts;
                if (_addedCanvasGroup)
                {
                    if (Application.isPlaying) Destroy(_canvasGroup);
                    else DestroyImmediate(_canvasGroup);
                }
            }
            _canvas = null;
            _canvasGroup = null;
            _addedCanvasGroup = false;
            _requestedOrder = null;
            _hasExternalPlacement = false;
            _acceptsInput = false;
            _layerType = ViewType.None;
            _layerBaseOrder = null;
            if (_pendingReleaseRuntimePanel == null)
                toolkitView?.SetStackInputAllowed(true);
            CurrentStackIndex = -1;
        }

        private void ScheduleDeferredPanelRelease(PanelHost host, PanelSettings runtimePanel, PanelSettings sourcePanel)
        {
            CleanupPendingPanelRelease(restoreHostPanel: false);
            _pendingReleaseHost = host;
            _pendingReleaseRuntimePanel = runtimePanel;
            _pendingReleaseSourcePanel = sourcePanel;
            var version = ++_releaseVersion;
            DeferredPanelReleaseAsync(version).Forget();
        }

        private async UniTaskVoid DeferredPanelReleaseAsync(int version)
        {
            await UniTask.Yield(PlayerLoopTiming.Update);
            await UniTask.Yield(PlayerLoopTiming.LastPreLateUpdate);
            if (this == null || _releaseVersion != version)
                return;

            CleanupPendingPanelRelease(restoreHostPanel: true);
            GetComponent<IUiToolkitView>()?.SetStackInputAllowed(true);
        }

        private void CleanupPendingPanelRelease(bool restoreHostPanel)
        {
            var host = _pendingReleaseHost;
            var runtimePanel = _pendingReleaseRuntimePanel;
            var sourcePanel = _pendingReleaseSourcePanel;
            _pendingReleaseHost = null;
            _pendingReleaseRuntimePanel = null;
            _pendingReleaseSourcePanel = null;

            if (restoreHostPanel && host != null && runtimePanel != null && host.panelSettings == runtimePanel)
            {
                GetComponent<IUiToolkitView>()?.PrepareForPanelReload();
                host.panelSettings = sourcePanel;
            }

            if (runtimePanel != null)
            {
                if (Application.isPlaying) Destroy(runtimePanel);
                else DestroyImmediate(runtimePanel);
            }
        }

        /// <summary>Creates and assigns the per-view runtime PanelSettings once before view initialization.</summary>
        internal void EnsureRuntimePanel()
        {
            _panelHost ??= GetComponent<PanelHost>();
            if (_panelHost == null) return;
#if !UNITY_6000_5_OR_NEWER
            if (_panelHost.parentUI != null) return;
#endif
            if (_runtimePanel != null) return;

            // If this pooled view is reused before a deferred panel release finished, reclaim the runtime panel.
            if (_pendingReleaseRuntimePanel != null)
            {
                _releaseVersion++;
                if (_panelHost.panelSettings == _pendingReleaseRuntimePanel)
                {
                    _runtimePanel = _pendingReleaseRuntimePanel;
                    _sourcePanel = _pendingReleaseSourcePanel;
                    _pendingReleaseHost = null;
                    _pendingReleaseRuntimePanel = null;
                    _pendingReleaseSourcePanel = null;
                    return;
                }
                CleanupPendingPanelRelease(restoreHostPanel: false);
            }

            _sourcePanel = _panelHost.panelSettings;
            if (_sourcePanel == null)
                throw new System.InvalidOperationException($"Mixed UI adapter on '{name}' requires PanelSettings.");
            _runtimePanel = Instantiate(_sourcePanel);
            _runtimePanel.name = $"{_sourcePanel.name} ({name} runtime)";
            // Use native PanelSettings scaling instead of CSS design.style.scale != 1 on screen-space UI panels:
            // Unity 6.6 RepaintPanels throws native assertions when overflow:hidden / ScrollView elements render
            // under a CSS-scaled ancestor, whereas ScaleWithScreenSize (540x960, Expand) keeps design scale == 1.
            if (_sourcePanel.renderMode == PanelRenderMode.ScreenSpaceOverlay &&
                _sourcePanel.targetTexture == null &&
                _sourcePanel.scaleMode == PanelScaleMode.ConstantPixelSize &&
                Mathf.Approximately(_sourcePanel.scale, 1f))
            {
                _runtimePanel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
                _runtimePanel.referenceResolution = new Vector2Int(540, 960);
                _runtimePanel.screenMatchMode = PanelScreenMatchMode.Expand;
            }
            GetComponent<IUiToolkitView>()?.PrepareForPanelReload();
#if !UNITY_6000_5_OR_NEWER
            SetNestedPanels(_runtimePanel, true);
#endif
            _panelHost.panelSettings = _runtimePanel;
#if !UNITY_6000_5_OR_NEWER
            GetComponent<IUiToolkitView>()?.RefreshHost();
#endif
        }

        private void ApplyToolkitOrder(int sortingOrder, bool acceptsInput, bool layered)
        {
            _panelHost ??= GetComponent<PanelHost>();
            if (_panelHost == null) return;
#if !UNITY_6000_5_OR_NEWER
            if (_panelHost.parentUI != null)
            {
                GetComponent<IUiToolkitView>()?.SetStackInputAllowed(acceptsInput);
                return;
            }
#endif
            EnsureRuntimePanel();
            _runtimePanel.sortingOrder = sortingOrder;
            if (layered || _requestedOrder.HasValue)
            {
                if (!_sourceRendererSortingCaptured)
                {
                    _sourceRendererOrder = _panelHost.sortingOrder;
                    _sourceRendererSortingCaptured = true;
                }
                _panelHost.sortingOrder = sortingOrder;
            }
            else
            {
                RestoreRendererSorting();
            }
            GetComponent<IUiToolkitView>()?.SetStackInputAllowed(acceptsInput);
        }

#if !UNITY_6000_5_OR_NEWER
        // Nested UIDocuments must share the parent's panel during a PanelSettings switch.
        private void SetNestedPanels(PanelSettings panel, bool rememberSources)
        {
            foreach (var nested in GetComponentsInChildren<UIDocument>(true))
            {
                if (nested == _panelHost)
                    continue;
                if (rememberSources && !_nestedPanelSources.ContainsKey(nested))
                    _nestedPanelSources.Add(nested, nested.panelSettings);
                if (nested.panelSettings != panel)
                    nested.panelSettings = panel;
            }
        }

        private void RestoreNestedPanels()
        {
            foreach (var source in _nestedPanelSources)
            {
                if (source.Key != null && source.Key.panelSettings != source.Value)
                    source.Key.panelSettings = source.Value;
            }
            _nestedPanelSources.Clear();
        }
#endif

        private void RestoreRendererSorting()
        {
            if (_panelHost != null && _sourceRendererSortingCaptured)
                _panelHost.sortingOrder = _sourceRendererOrder;
            _sourceRendererSortingCaptured = false;
        }

        private void ApplyCanvasOrder(int sortingOrder, bool acceptsInput)
        {
            if (_canvas == null)
            {
                _canvas = GetComponent<Canvas>();
                if (_canvas == null) return;
                _sourceCanvasOrder = _canvas.sortingOrder;
                _sourceOverrideSorting = _canvas.overrideSorting;
            }
            _canvas.overrideSorting = true;
            _canvas.sortingOrder = sortingOrder;
            if (_canvasGroup == null)
            {
                _canvasGroup = _canvas.GetComponent<CanvasGroup>();
                if (_canvasGroup == null)
                {
                    _canvasGroup = _canvas.gameObject.AddComponent<CanvasGroup>();
                    _addedCanvasGroup = true;
                }
                else
                {
                    _sourceCanvasGroupInteractable = _canvasGroup.interactable;
                    _sourceCanvasGroupBlocksRaycasts = _canvasGroup.blocksRaycasts;
                }
            }
            _canvasGroup.interactable = acceptsInput;
            _canvasGroup.blocksRaycasts = acceptsInput;
        }

        private void OnDestroy()
        {
            _releaseVersion++;
            CleanupPendingPanelRelease(restoreHostPanel: false);
            ReleaseInternal(allowDeferred: false);
        }
    }
}
