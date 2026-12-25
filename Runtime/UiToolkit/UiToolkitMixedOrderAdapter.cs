namespace UniGame.UiSystem.Runtime.UiToolkit
{
#if !UNITY_6000_5_OR_NEWER
    using System.Collections.Generic;
#endif
    using Cysharp.Threading.Tasks;
    using UnityEngine;
    using UnityEngine.UI;
    using UnityEngine.UIElements;
    using UniModules.UniGame.UiSystem.Runtime;
    using UniGame.UiSystem.Runtime.WindowStackControllers;
#if UNITY_6000_5_OR_NEWER
    using PanelHost = UnityEngine.UIElements.PanelRenderer;
#else
    using PanelHost = UnityEngine.UIElements.UIDocument;
#endif

    /// <summary>
    /// Applies one ViewSystem stack position to a UI Toolkit host. Compatible screen-space hosts
    /// share their layer PanelSettings asset via PanelRenderer.sortingOrder; isolated or legacy
    /// hosts receive a runtime PanelSettings clone and restore their source asset on release.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UiToolkitMixedOrderAdapter : MonoBehaviour
    {
        internal const int LayerCapacity = 100;
        internal const int DefaultOrderStep = 10;

        [SerializeField] private int orderStep = DefaultOrderStep;

        private PanelHost _panelHost;
        private PanelSettings _sourcePanel;
        private PanelSettings _runtimePanel;
        private PanelSettings _sharedLayerPanel;
        private bool _requiresIsolatedPanel;
        private PanelHost _pendingReleaseHost;
        private PanelSettings _pendingReleaseRuntimePanel;
        private PanelSettings _pendingReleaseCurrentPanel;
        private PanelSettings _pendingReleaseSourcePanel;
        private int _releaseVersion;
        private Canvas _canvas;
        private Canvas _pendingReleaseCanvas;
        private GraphicRaycaster _raycaster;
        private GraphicRaycaster _pendingReleaseRaycaster;
        private GraphicRaycaster _destroyingRaycaster;
        private CanvasGroup _canvasGroup;
        private CanvasGroup _pendingReleaseCanvasGroup;
        private bool _addedCanvas;
        private bool _addedRaycaster;
        private bool _addedCanvasGroup;
        private int _canvasReleaseVersion;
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
                    CurrentStackIndex < 0 ? layerType : _layerType,
                    null,
                    _sharedLayerPanel,
                    _requiresIsolatedPanel);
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
                ApplyCurrent(CurrentStackIndex, _acceptsInput, _layerType, null, _sharedLayerPanel, _requiresIsolatedPanel);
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
            ApplyCurrent(stackIndex, acceptsInput, layerType, layerBaseOrder, null, false);
            _hasExternalPlacement = true;
        }

        internal void Apply(
            int stackIndex,
            bool acceptsInput,
            ViewType layerType,
            int? layerBaseOrder,
            PanelSettings sharedLayerPanel,
            bool requiresIsolatedPanel)
        {
            ApplyCurrent(stackIndex, acceptsInput, layerType, layerBaseOrder, sharedLayerPanel, requiresIsolatedPanel);
            _hasExternalPlacement = true;
        }

        private void ApplyCurrent(
            int stackIndex,
            bool acceptsInput,
            ViewType layerType,
            int? layerBaseOrder = null,
            PanelSettings sharedLayerPanel = null,
            bool requiresIsolatedPanel = false)
        {
            var layered = HasLayerRange(layerType);
            var resolvedBaseOrder = layered ? ResolveLayerBaseOrder(layerType, layerBaseOrder) : (int?)null;
            var sortingOrder = CalculateSortingOrder(stackIndex, layerType, resolvedBaseOrder);

            CurrentStackIndex = stackIndex;
            _acceptsInput = acceptsInput;
            _layerType = layerType;
            _layerBaseOrder = resolvedBaseOrder;
            _sharedLayerPanel = sharedLayerPanel;
            _requiresIsolatedPanel = requiresIsolatedPanel;
            ApplyToolkitOrder(sortingOrder, acceptsInput, layered, resolvedBaseOrder);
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
            var needsPanelRestore = _panelHost != null &&
                ((_runtimePanel != null && _panelHost.panelSettings == _runtimePanel) ||
                 (_sourcePanel != null && _panelHost.panelSettings != _sourcePanel));
            if (needsPanelRestore)
            {
                if (allowDeferred && UiToolkitPointerDispatchGuard.ShouldDeferTeardown(toolkitView))
                {
                    toolkitView?.SetVisible(false);
                    toolkitView?.SetStackInputAllowed(false);
                    ScheduleDeferredPanelRelease(_panelHost, _runtimePanel, _sourcePanel, _panelHost.panelSettings);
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
                    if (_runtimePanel != null)
                    {
                        if (Application.isPlaying) Destroy(_runtimePanel);
                        else DestroyImmediate(_runtimePanel);
                    }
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
            _sharedLayerPanel = null;
            _requiresIsolatedPanel = false;
            _panelHost = null;

            if (_canvas != null)
            {
                if (_addedCanvas)
                {
                    _canvas.overrideSorting = false;
                    if (_addedRaycaster && _raycaster != null)
                        _raycaster.enabled = false;
                    if (_canvasGroup != null)
                    {
                        _canvasGroup.interactable = _sourceCanvasGroupInteractable;
                        _canvasGroup.blocksRaycasts = _sourceCanvasGroupBlocksRaycasts;
                    }

                    if (allowDeferred && Application.isPlaying)
                    {
                        ScheduleDeferredCanvasRelease(
                            _canvas,
                            _addedRaycaster ? _raycaster : null,
                            _addedCanvasGroup ? _canvasGroup : null);
                    }
                    else
                    {
                        if (_addedRaycaster && _raycaster != null)
                        {
                            if (Application.isPlaying) Destroy(_raycaster);
                            else DestroyImmediate(_raycaster);
                        }
                        if (_addedCanvasGroup && _canvasGroup != null)
                        {
                            if (Application.isPlaying) Destroy(_canvasGroup);
                            else DestroyImmediate(_canvasGroup);
                        }
                        if (!Application.isPlaying)
                            DestroyImmediate(_canvas);
                    }
                }
                else
                {
                    _canvas.overrideSorting = _sourceOverrideSorting;
                    _canvas.sortingOrder = _sourceCanvasOrder;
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
                }
            }
            else if (_canvasGroup != null)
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
            _raycaster = null;
            _canvasGroup = null;
            _addedCanvas = false;
            _addedRaycaster = false;
            _addedCanvasGroup = false;
            _requestedOrder = null;
            _hasExternalPlacement = false;
            _acceptsInput = false;
            _layerType = ViewType.None;
            _layerBaseOrder = null;
            if (_pendingReleaseRuntimePanel == null && _pendingReleaseCurrentPanel == null)
                toolkitView?.SetStackInputAllowed(true);
            CurrentStackIndex = -1;
        }

        private void ScheduleDeferredPanelRelease(
            PanelHost host,
            PanelSettings runtimePanel,
            PanelSettings sourcePanel,
            PanelSettings currentPanel)
        {
            CleanupPendingPanelRelease(restoreHostPanel: false);
            _pendingReleaseHost = host;
            _pendingReleaseRuntimePanel = runtimePanel;
            _pendingReleaseCurrentPanel = currentPanel;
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
            var currentPanel = _pendingReleaseCurrentPanel;
            var sourcePanel = _pendingReleaseSourcePanel;
            _pendingReleaseHost = null;
            _pendingReleaseRuntimePanel = null;
            _pendingReleaseCurrentPanel = null;
            _pendingReleaseSourcePanel = null;

            var expectedCurrent = currentPanel != null ? currentPanel : runtimePanel;
            if (restoreHostPanel && host != null && expectedCurrent != null && host.panelSettings == expectedCurrent)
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

        private void ReclaimPendingPanelRelease()
        {
            if (_pendingReleaseRuntimePanel == null && _pendingReleaseCurrentPanel == null)
                return;

            _releaseVersion++;
            var pendingHost = _pendingReleaseHost;
            var pendingRuntime = _pendingReleaseRuntimePanel;
            var pendingCurrent = _pendingReleaseCurrentPanel;
            var pendingSource = _pendingReleaseSourcePanel;
            _pendingReleaseHost = null;
            _pendingReleaseRuntimePanel = null;
            _pendingReleaseCurrentPanel = null;
            _pendingReleaseSourcePanel = null;

            var expectedCurrent = pendingCurrent != null ? pendingCurrent : pendingRuntime;
            if (pendingHost == _panelHost && _panelHost.panelSettings == expectedCurrent)
            {
                _sourcePanel = pendingSource;
                _runtimePanel = pendingRuntime;
                return;
            }

            if (pendingRuntime != null)
            {
                if (Application.isPlaying) Destroy(pendingRuntime);
                else DestroyImmediate(pendingRuntime);
            }
        }

        internal static bool IsShareableScreenSpacePanel(PanelSettings panel) =>
            panel != null &&
            panel.renderMode == PanelRenderMode.ScreenSpaceOverlay &&
            panel.targetTexture == null &&
            panel.scaleMode == PanelScaleMode.ScaleWithScreenSize;

        private static bool IsCompatibleWithSharedLayerPanel(PanelSettings sourcePanel, PanelSettings sharedLayerPanel) =>
            IsShareableScreenSpacePanel(sourcePanel) &&
            IsShareableScreenSpacePanel(sharedLayerPanel) &&
            sourcePanel.referenceResolution == sharedLayerPanel.referenceResolution &&
            sourcePanel.screenMatchMode == sharedLayerPanel.screenMatchMode &&
            ReferenceEquals(sourcePanel.themeStyleSheet, sharedLayerPanel.themeStyleSheet) &&
            ReferenceEquals(sourcePanel.textSettings, sharedLayerPanel.textSettings) &&
            sourcePanel.clearColor == sharedLayerPanel.clearColor &&
            sourcePanel.clearDepthStencil == sharedLayerPanel.clearDepthStencil;

        private static PanelSettings ResolveSharedPanelCandidate(
            PanelSettings sourcePanel,
            PanelSettings sharedLayerPanel,
            bool layered,
            int? resolvedBaseOrder,
            int sortingOrder)
        {
            var expectedPanelOrder = layered && resolvedBaseOrder.HasValue ? resolvedBaseOrder.Value : sortingOrder;
            if (IsShareableScreenSpacePanel(sourcePanel) && sourcePanel.sortingOrder == expectedPanelOrder)
                return sourcePanel;
            if (layered && resolvedBaseOrder.HasValue &&
                sharedLayerPanel != null &&
                sharedLayerPanel.sortingOrder == resolvedBaseOrder.Value &&
                IsCompatibleWithSharedLayerPanel(sourcePanel, sharedLayerPanel))
                return sharedLayerPanel;
            return null;
        }

        /// <summary>Selects a shared layer PanelSettings or creates a runtime clone once before view initialization.</summary>
        internal void PreparePanel(
            ViewType layerType = ViewType.None,
            int? layerBaseOrder = null,
            PanelSettings sharedLayerPanel = null,
            bool requiresIsolatedPanel = false,
            int? predictedSortingOrder = null)
        {
            _panelHost ??= GetComponent<PanelHost>();
            if (_panelHost == null) return;
#if !UNITY_6000_5_OR_NEWER
            if (_panelHost.parentUI != null) return;
#endif
            ReclaimPendingPanelRelease();
            if (_sourcePanel == null)
                _sourcePanel = _panelHost.panelSettings;
            if (_sourcePanel == null)
                throw new System.InvalidOperationException($"Mixed UI adapter on '{name}' requires PanelSettings.");

            var layered = HasLayerRange(layerType);
            _layerType = layerType;
            _layerBaseOrder = layered ? layerBaseOrder : null;
            _sharedLayerPanel = sharedLayerPanel;
            _requiresIsolatedPanel = requiresIsolatedPanel;

            PanelSettings sharedCandidate = null;
            if (!requiresIsolatedPanel && (!layered || _layerBaseOrder.HasValue))
            {
                var expectedOrder = layered ? _layerBaseOrder.Value : predictedSortingOrder ?? _requestedOrder ?? 0;
                sharedCandidate = ResolveSharedPanelCandidate(
                    _sourcePanel, sharedLayerPanel, layered, _layerBaseOrder, expectedOrder);
            }

            if (sharedCandidate != null)
            {
                if (_panelHost.panelSettings != sharedCandidate &&
                    UiToolkitPointerDispatchGuard.ShouldDeferTeardown(GetComponent<IUiToolkitView>()))
                    return;
                SwitchToSharedPanel(sharedCandidate);
                return;
            }

            EnsureRuntimePanel();
        }

        private void SwitchToSharedPanel(PanelSettings sharedPanel)
        {
            var oldRuntimePanel = _runtimePanel;
            if (_panelHost.panelSettings != sharedPanel)
            {
                GetComponent<IUiToolkitView>()?.PrepareForPanelReload();
#if !UNITY_6000_5_OR_NEWER
                if (ReferenceEquals(sharedPanel, _sourcePanel))
                    RestoreNestedPanels();
                else
                    SetNestedPanels(sharedPanel, true);
#endif
                _panelHost.panelSettings = sharedPanel;
#if !UNITY_6000_5_OR_NEWER
                GetComponent<IUiToolkitView>()?.RefreshHost();
#endif
            }

            if (oldRuntimePanel != null)
            {
                _runtimePanel = null;
                if (Application.isPlaying) Destroy(oldRuntimePanel);
                else DestroyImmediate(oldRuntimePanel);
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
            ReclaimPendingPanelRelease();
            if (_runtimePanel != null) return;

            if (_sourcePanel == null)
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

        private void ApplyToolkitOrder(int sortingOrder, bool acceptsInput, bool layered, int? resolvedBaseOrder)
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
            ReclaimPendingPanelRelease();
            if (_sourcePanel == null)
                _sourcePanel = _panelHost.panelSettings;
            if (_sourcePanel == null)
                throw new System.InvalidOperationException($"Mixed UI adapter on '{name}' requires PanelSettings.");

            var sharedCandidate = !_requiresIsolatedPanel
                ? ResolveSharedPanelCandidate(_sourcePanel, _sharedLayerPanel, layered, resolvedBaseOrder, sortingOrder)
                : null;
            if (sharedCandidate != null)
            {
                if (_panelHost.panelSettings != sharedCandidate &&
                    UiToolkitPointerDispatchGuard.ShouldDeferTeardown(GetComponent<IUiToolkitView>()))
                {
                    if (_runtimePanel != null)
                        _runtimePanel.sortingOrder = sortingOrder;
                }
                else
                {
                    SwitchToSharedPanel(sharedCandidate);
                }

                if (!_sourceRendererSortingCaptured)
                {
                    _sourceRendererOrder = _panelHost.sortingOrder;
                    _sourceRendererSortingCaptured = true;
                }
                _panelHost.sortingOrder = sortingOrder;
                GetComponent<IUiToolkitView>()?.SetStackInputAllowed(acceptsInput);
                return;
            }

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

        private void ScheduleDeferredCanvasRelease(Canvas canvas, GraphicRaycaster raycaster, CanvasGroup canvasGroup)
        {
            _pendingReleaseCanvas = canvas;
            _pendingReleaseRaycaster = raycaster;
            _pendingReleaseCanvasGroup = canvasGroup;
            var version = ++_canvasReleaseVersion;
            DeferredCanvasReleaseAsync(version).Forget();
        }

        private async UniTaskVoid DeferredCanvasReleaseAsync(int version)
        {
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (this == null || _canvasReleaseVersion != version)
                return;

            var raycaster = _pendingReleaseRaycaster;
            _pendingReleaseRaycaster = null;
            if (raycaster != null)
            {
                _destroyingRaycaster = raycaster;
                Destroy(raycaster);
            }

            // Wait one frame so Unity finishes destroying GraphicRaycaster before removing its required Canvas.
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (this == null || _canvasReleaseVersion != version)
                return;

            var canvasGroup = _pendingReleaseCanvasGroup;
            _pendingReleaseCanvasGroup = null;
            if (canvasGroup != null)
                Destroy(canvasGroup);

            var canvas = _pendingReleaseCanvas;
            _pendingReleaseCanvas = null;
            if (canvas != null)
                Destroy(canvas);
        }

        private void OnEnable()
        {
            if (!_hasExternalPlacement || _canvas == null)
                return;

            var sortingOrder = CalculateSortingOrder(CurrentStackIndex, _layerType, _layerBaseOrder);
            _canvas.overrideSorting = true;
            _canvas.sortingOrder = sortingOrder;
        }

        private void ApplyCanvasOrder(int sortingOrder, bool acceptsInput)
        {
            var parentCanvas = transform.parent != null
                ? transform.parent.GetComponentInParent<Canvas>(true)
                : null;

            if (_canvas == null)
            {
                _canvas = GetComponent<Canvas>();
                if (_canvas != null && _canvas == _pendingReleaseCanvas)
                {
                    _canvasReleaseVersion++;
                    _pendingReleaseCanvas = null;
                    _addedCanvas = true;
                    if (_pendingReleaseRaycaster != null)
                    {
                        _raycaster = _pendingReleaseRaycaster;
                        _pendingReleaseRaycaster = null;
                        _addedRaycaster = true;
                        _raycaster.enabled = true;
                    }
                    if (_pendingReleaseCanvasGroup != null)
                    {
                        _canvasGroup = _pendingReleaseCanvasGroup;
                        _pendingReleaseCanvasGroup = null;
                        _addedCanvasGroup = true;
                    }
                }
                else if (_canvas != null)
                {
                    _sourceCanvasOrder = _canvas.sortingOrder;
                    _sourceOverrideSorting = _canvas.overrideSorting;
                }
                else if (_panelHost == null && parentCanvas != null)
                {
                    // A uGUI view without its own Canvas renders on the parent layout Canvas behind any
                    // UI Toolkit PanelRenderer at higher sorting orders. Add a nested Canvas + GraphicRaycaster
                    // so the mixed stack can sort and raycast it above UI Toolkit views.
                    _canvas = gameObject.AddComponent<Canvas>();
                    _addedCanvas = true;
                    _canvas.additionalShaderChannels = parentCanvas.additionalShaderChannels;
                    if (SortingLayer.IsValid(parentCanvas.sortingLayerID))
                        _canvas.sortingLayerID = parentCanvas.sortingLayerID;
                }
                else
                {
                    return;
                }
            }

            if (_addedCanvas && (_raycaster == null || _raycaster == _destroyingRaycaster))
            {
                var existing = _canvas.GetComponent<GraphicRaycaster>();
                if (existing != null && existing != _destroyingRaycaster)
                {
                    _raycaster = existing;
                }
                else
                {
                    _raycaster = _canvas.gameObject.AddComponent<GraphicRaycaster>();
                    _addedRaycaster = true;
                    var parentRaycaster = parentCanvas != null ? parentCanvas.GetComponent<GraphicRaycaster>() : null;
                    if (parentRaycaster != null)
                    {
                        _raycaster.ignoreReversedGraphics = parentRaycaster.ignoreReversedGraphics;
                        _raycaster.blockingObjects = parentRaycaster.blockingObjects;
                        _raycaster.blockingMask = parentRaycaster.blockingMask;
                    }
                }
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
            _canvasReleaseVersion++;
            _pendingReleaseCanvas = null;
            _pendingReleaseRaycaster = null;
            _pendingReleaseCanvasGroup = null;
            CleanupPendingPanelRelease(restoreHostPanel: false);
            ReleaseInternal(allowDeferred: false);
        }
    }
}
