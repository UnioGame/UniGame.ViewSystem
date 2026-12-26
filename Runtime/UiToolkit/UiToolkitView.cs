namespace UniGame.UiSystem.Runtime.UiToolkit
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using Cysharp.Threading.Tasks;
    using UniGame.Core.Runtime;
    using UniGame.ViewSystem.Runtime;
    using UniGame.ViewSystem.Runtime.Views.Abstract;
    using UnityEngine;
    using UnityEngine.UIElements;
#if UNITY_6000_5_OR_NEWER
    using PanelHost = UnityEngine.UIElements.PanelRenderer;
#else
    using PanelHost = UnityEngine.UIElements.UIDocument;
#endif

    /// <summary>Tracks whether any UI Toolkit panel is currently inside a pointer/click event dispatch.</summary>
    internal static class UiToolkitPointerDispatchGuard
    {
        private static bool s_isDispatching;
        private static bool s_resetScheduled;
        private static int s_markFrame = -1;

        public static bool IsDispatching => s_isDispatching;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            s_isDispatching = false;
            s_resetScheduled = false;
            s_markFrame = -1;
        }

        public static void Mark()
        {
            s_isDispatching = true;
            s_markFrame = Time.frameCount;
            if (s_resetScheduled)
                return;
            s_resetScheduled = true;
            ResetAtPreLateUpdateAsync().Forget();
        }

        public static bool ShouldDeferTeardown(IUiToolkitView view)
        {
            if (!Application.isPlaying)
                return false;
            if (s_isDispatching)
                return true;
            return view != null && view.HasActivePointerState;
        }

        private static async UniTaskVoid ResetAtPreLateUpdateAsync()
        {
            while (true)
            {
                var markedFrame = s_markFrame;
                // EventSystem.Update() runs during Update; resetting at PreLateUpdate ensures
                // IsDispatching stays true for the entire Update dispatch and is false by LastPreLateUpdate.
                await UniTask.Yield(PlayerLoopTiming.PreLateUpdate);
                if (s_markFrame == markedFrame)
                    break;
            }
            s_isDispatching = false;
            s_resetScheduled = false;
        }
    }

    /// <summary>Global notification fired right when a UITK view finishes its layout/TMP warm-up and reveals.</summary>
    public static class UiToolkitViewEvents
    {
        public static event Action<IUiToolkitView> AnyFirstVisible;

        internal static void NotifyFirstVisible(IUiToolkitView view) => AnyFirstVisible?.Invoke(view);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() => AnyFirstVisible = null;
    }

    /// <summary>Exposes a non-generic UI Toolkit host to ViewSystem adapters and bindings.</summary>
    public interface IUiToolkitView
    {
        bool AcceptInput { get; set; }
        bool HasActivePointerState { get; }
        bool IsParked { get; }
#if UNITY_6000_5_OR_NEWER
        PanelRenderer PanelRenderer { get; }
#else
        UIDocument UiDocument { get; }
        void RefreshHost();
#endif
        VisualElement Root { get; }
        void AddUnbind(Action unbind);
        void SetVisible(bool visible);
        void SetParked(bool parked);
        void SetStackInputAllowed(bool allowed);
        void PrepareForPanelReload();
        void FocusFirstFocusable();
        UniTask WaitForFirstVisibleFrameAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>Hosts a UI Toolkit tree and binds it to a ViewSystem model.</summary>
    public abstract class UiToolkitView<TViewModel> : View<TViewModel>, IUiToolkitView
        where TViewModel : class, IViewModel
    {
        public const string ContentClassName = "view-system-content";
        public const string HiddenClassName = "view-system-hidden";

        /// <summary>Let pointer events reach panels beneath this view outside its interactive elements.</summary>
        protected virtual bool IgnoreRootPicking => false;

        public bool acceptInput = true;

        private static readonly EventCallback<ClickEvent> OnRootClick = static _ => UiToolkitPointerDispatchGuard.Mark();
        private static readonly EventCallback<NavigationSubmitEvent> OnRootSubmit = static _ => UiToolkitPointerDispatchGuard.Mark();

        private readonly UiToolkitViewAnimation _toolkitAnimation = new();
        private readonly List<Action> _unbindActions = new();
        private readonly Dictionary<VisualElement, PickingMode> _sourcePickingModes = new();
        private PanelHost _panelHost;
        private VisualElement _root;
        private VisualElement _content;
        private VisualElement _boundRoot;
        private VisualElement _pickingRoot;
        private VisualElement _guardedRoot;
        private bool _hasPointerHover;
        private int _pressedPointerMask;
        private bool _suspended;
        private bool _parked;
        private bool _acceptInputBeforePark = true;
        private bool _requestedVisible;
        private bool _stackAllowsInput = true;
        private bool _initializing;
        private bool _layoutWarmed;
        private bool _revealing;
        private int _revealVersion;
        private bool? _appliedAcceptsInput;
        private UniTaskCompletionSource _firstVisibleTcs;
#if UNITY_6000_5_OR_NEWER
        private int _lastPanelVersion = -1;
#endif

        public bool AcceptInput
        {
            get => acceptInput;
            set
            {
                acceptInput = value;
                ApplyVisibility();
            }
        }
        private PanelHost Host => _panelHost != null ? _panelHost : _panelHost = GetComponent<PanelHost>();
#if UNITY_6000_5_OR_NEWER
        public PanelRenderer PanelRenderer => Host;
#else
        public UIDocument UiDocument => Host;
#endif
        public VisualElement Root => _root;
        public bool HasActivePointerState => _hasPointerHover || _pressedPointerMask != 0;
        public bool IsParked => _parked;
        public bool IsToolkitReady => !_suspended && _root != null && _content != null;
        public bool HasActiveHost => Host != null && Host.enabled && Host.gameObject.activeInHierarchy;
        protected override bool YieldAfterInitialize => !UiToolkitPerfTrace.EnableStep1Optimizations;
        /// <summary>When true, hides _content with visibility:hidden for 1 frame so layout settles before first paint.</summary>
        protected virtual bool UseLayoutWarmup => false;
#if UNITY_6000_5_OR_NEWER
        private bool IsNestedHost => false;
#else
        private bool IsNestedHost => Host != null && Host.parentUI != null;
#endif

        protected override IViewAnimation SelectAnimation() => _toolkitAnimation;

        protected override async UniTask OnInitialize(TViewModel model)
        {
            LifeTime.AddCleanUpAction(ClearBindings);
            LifeTime.AddCleanUpAction(DetachHost);
            await base.OnInitialize(model);

            _initializing = true;
            try
            {
                ClearBindings();
                _requestedVisible = false;
                if (!gameObject.activeInHierarchy || !HasActiveHost)
                    return;

                AttachHost();
                RefreshTree();
                if (!IsToolkitReady)
                {
                    var waitTicks = UiToolkitPerfTrace.NowTicks();
                    await UniTask.WaitUntil(() => IsToolkitReady).AttachExternalCancellation(LifeTime.Token);
                    UiToolkitPerfTrace.RecordWaitReady(this, UiToolkitPerfTrace.ElapsedMs(waitTicks));
                }
                await BindCurrentTree(model);
            }
            finally
            {
                _initializing = false;
            }
        }

        /// <summary>Bind the current model to the current UI Toolkit tree.</summary>
        protected virtual UniTask OnInitializeToolkit(TViewModel model, VisualElement root) => UniTask.CompletedTask;

        public T Q<T>(string elementName) where T : VisualElement
        {
            var element = Root?.Q<T>(elementName);
            if (element == null)
                throw Error($"required element '{elementName}' ({typeof(T).Name}) was not found");
            return element;
        }

        public bool TryQ<T>(string elementName, out T element) where T : VisualElement
        {
            element = Root?.Q<T>(elementName);
            return element != null;
        }

        public void AddUnbind(Action unbind)
        {
            if (unbind != null) _unbindActions.Add(unbind);
        }

        public void ClearBindings()
        {
            for (var index = _unbindActions.Count - 1; index >= 0; index--)
            {
                try { _unbindActions[index]?.Invoke(); }
                catch (Exception exception) { Debug.LogException(exception, this); }
            }
            _unbindActions.Clear();
            _boundRoot = null;
        }

        public void PrepareForPanelReload()
        {
            ReleaseLivePointerAndFocusState();
            UnregisterPointerGuard();
            ClearBindings();
            CompleteFirstVisible();
            RestorePickingModes();
            _root = null;
            _content = null;
            _hasPointerHover = false;
            _pressedPointerMask = 0;
            _layoutWarmed = false;
            _revealing = false;
            _revealVersion++;
            CompleteFirstVisible();
#if UNITY_6000_5_OR_NEWER
            _lastPanelVersion = -1;
#endif
        }

#if !UNITY_6000_5_OR_NEWER
        public void RefreshHost()
        {
            if (!HasActiveHost)
            {
                if (_root != null)
                    PrepareForPanelReload();
                return;
            }

            var root = Host.rootVisualElement;
            if (root == null || root.childCount == 0 || root.panel == null)
            {
                if (_root != null)
                    PrepareForPanelReload();
                return;
            }

            if (ReferenceEquals(_root, root) && _content != null && _content.panel != null)
                return;

            PrepareForPanelReload();
            SetRoot(root);
        }

        private void LateUpdate() => RefreshHost();
#endif

        public void SetVisible(bool visible)
        {
            _requestedVisible = visible;
            ApplyVisibility();
        }

        /// <summary>
        /// Parks or unparks a resident UI Toolkit view without destroying its VisualTree, bindings,
        /// runtime PanelSettings, or text cache. Parked views stay hidden with forceRenderingOff=true
        /// and reveal synchronously in 0 frames when unparked.
        /// </summary>
        public void SetParked(bool parked)
        {
            if (_parked == parked)
                return;

            _parked = parked;
            if (parked)
            {
                _acceptInputBeforePark = acceptInput;
                ReleaseLivePointerAndFocusState();
                acceptInput = false;
            }
            else
            {
                acceptInput = _acceptInputBeforePark;
            }

#if UNITY_6000_5_OR_NEWER
            if (Host != null)
                Host.forceRenderingOff = parked;
#endif
            ApplyVisibility();
        }

        public void SetStackInputAllowed(bool allowed)
        {
            _stackAllowsInput = allowed;
            ApplyVisibility();
        }

        public void FocusFirstFocusable()
        {
            if (acceptInput)
                Root?.Query<VisualElement>().Where(element => element.focusable && element.enabledInHierarchy).First()?.Focus();
        }

        public UniTask WaitForFirstVisibleFrameAsync(CancellationToken cancellationToken = default)
        {
            if (this == null || IsTerminated || _layoutWarmed || !UseLayoutWarmup || !Application.isPlaying || Model == null)
                return UniTask.CompletedTask;

            _firstVisibleTcs ??= new UniTaskCompletionSource();
            return cancellationToken.CanBeCanceled
                ? _firstVisibleTcs.Task.AttachExternalCancellation(cancellationToken)
                : _firstVisibleTcs.Task;
        }

        private void CompleteFirstVisible()
        {
            var tcs = _firstVisibleTcs;
            _firstVisibleTcs = null;
            tcs?.TrySetResult();
        }

        protected override void OnViewEnable()
        {
            base.OnViewEnable();
            _suspended = false;
            AttachHost();
            if (Model == null)
                return;
            RefreshTree();
            SetVisible(Status.CurrentValue is ViewStatus.Showing or ViewStatus.Shown or ViewStatus.Hiding);
            if (IsToolkitReady && _boundRoot != Root)
                BindCurrentTree(Model).Forget();
        }

        protected override UniTask BeforeShowProgress(ILifeTime progressLifeTime) =>
            WaitForFirstVisibleFrameAsync(progressLifeTime.Token);

        protected override async UniTask AfterHideProgress(ILifeTime progressLifeTime)
        {
            if (!Application.isPlaying)
                return;

            SetVisible(false);
            ReleaseLivePointerAndFocusState();

            // Defer PanelRenderer teardown out of any active EventDispatcherGate AND across one full
            // EventSystem.Update() cycle with pickingMode=Ignore so PanelEventHandler flushes
            // OnPointerExit / PointerLeaveEvent onto live VisualElements before PanelRenderer releases
            // their native resources.
            if (!UiToolkitPointerDispatchGuard.ShouldDeferTeardown(this))
                return;

            // If close was triggered while a pointer is still pressed (e.g. a PointerDown handler),
            // wait briefly for release/cancel so PanelEventHandler.OnPointerUp runs on live elements.
            const int maxPressedWaitFrames = 30;
            var waited = 0;
            while (_pressedPointerMask != 0 && waited < maxPressedWaitFrames && !progressLifeTime.IsTerminated)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, progressLifeTime.Token);
                waited++;
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2) && Input.touchCount == 0)
                    _pressedPointerMask = 0;
#endif
            }

            // Wait for the next frame's EventSystem.Update() to complete with pickingMode=Ignore,
            // then tear down at LastPreLateUpdate (strictly after PreLateUpdate resets IsDispatching).
            await UniTask.Yield(PlayerLoopTiming.Update, progressLifeTime.Token);
            await UniTask.Yield(PlayerLoopTiming.LastPreLateUpdate, progressLifeTime.Token);

            ReleaseLivePointerAndFocusState();
            _hasPointerHover = false;
            _pressedPointerMask = 0;
        }

        protected override void OnViewDisable()
        {
            _suspended = true;
            if (_parked)
            {
                _parked = false;
                acceptInput = _acceptInputBeforePark;
            }
#if UNITY_6000_5_OR_NEWER
            if (Host != null)
                Host.forceRenderingOff = false;
#endif
            DetachHost();
            try
            {
                ApplyVisibility();
            }
            catch (InvalidOperationException)
            {
                // PanelRenderer may already have released VisualElement resources during OnDisable.
            }
            PrepareForPanelReload();
            _stackAllowsInput = true;
            base.OnViewDisable();
        }

        protected override void OnViewStatus(ViewStatus status)
        {
            base.OnViewStatus(status);
            SetVisible(status is ViewStatus.Showing or ViewStatus.Shown or ViewStatus.Hiding);
            if (status == ViewStatus.Closed)
            {
                if (_parked)
                {
                    _parked = false;
                    acceptInput = _acceptInputBeforePark;
                }
#if UNITY_6000_5_OR_NEWER
                if (Host != null)
                    Host.forceRenderingOff = false;
#endif
                DetachHost();
                UnregisterPointerGuard();
                ClearBindings();
                CompleteFirstVisible();
            }
        }

        private async UniTask BindCurrentTree(TViewModel model)
        {
            var root = Root;
            if (model == null || root == null || !isActiveAndEnabled || ReferenceEquals(_boundRoot, root))
                return;
            ClearBindings();
            var bindTicks = UiToolkitPerfTrace.NowTicks();
            await OnInitializeToolkit(model, root);
            UiToolkitPerfTrace.RecordBind(this, UiToolkitPerfTrace.ElapsedMs(bindTicks));
            if (ReferenceEquals(_root, root) && isActiveAndEnabled && !IsTerminated)
            {
                _boundRoot = root;
                _appliedAcceptsInput = null;
                ApplyVisibility();
            }
        }

        private void RefreshTree()
        {
            if (Host == null)
                throw Error("UI Toolkit host component is missing");
            if (Host.panelSettings == null && !IsNestedHost)
                throw Error("UI Toolkit host PanelSettings is missing");
            if (Host.visualTreeAsset == null)
                throw Error("UI Toolkit host VisualTreeAsset is missing");
#if !UNITY_6000_5_OR_NEWER
            RefreshHost();
#endif
            ApplyVisibility();
        }

        private void AttachHost()
        {
            var host = Host;
            if (host == null || !host.enabled || !host.gameObject.activeInHierarchy)
                return;
#if UNITY_6000_5_OR_NEWER
            host.UnregisterUIReloadCallback(OnPanelRendererReload);
            host.RegisterUIReloadCallback(OnPanelRendererReload);
#else
            RefreshHost();
#endif
        }

        private void DetachHost()
        {
#if UNITY_6000_5_OR_NEWER
            if (Host != null)
                Host.UnregisterUIReloadCallback(OnPanelRendererReload);
#endif
        }

#if UNITY_6000_5_OR_NEWER
        private void OnPanelRendererReload(PanelRenderer renderer, VisualElement root, int version)
        {
            if (IsTerminated || Status.CurrentValue == ViewStatus.Closed)
                return;
            // Ignore a stale tree from the previous PanelSettings while PanelRenderer is switching to its runtime panel.
            if (root?.panel is IRuntimePanel runtimePanel &&
                renderer != null &&
                renderer.panelSettings != null &&
                !ReferenceEquals(runtimePanel.panelSettings, renderer.panelSettings))
                return;
            if (version == _lastPanelVersion && ReferenceEquals(root, _root))
                return;
            _lastPanelVersion = version;
            SetRoot(root, deferBind: Application.isPlaying);
        }
#endif

        private void SetRoot(VisualElement root, bool deferBind = false)
        {
            if (root == null)
                return;
            var content = root.Q<VisualElement>(className: ContentClassName);
            if (content == null || ReferenceEquals(content, root))
                throw Error($"UXML content element with class '{ContentClassName}' is missing");

            if (!ReferenceEquals(_pickingRoot, root) ||
                (ReferenceEquals(_root, root) && !ReferenceEquals(_content, content)))
            {
                RestorePickingModes();
                _pickingRoot = root;
            }
            var changed = !ReferenceEquals(_root, root) || !ReferenceEquals(_content, content);
            if (changed)
            {
                UnregisterPointerGuard();
                ClearBindings();
                _root = root;
                _content = content;
                RegisterPointerGuard(root);
            }
            _suspended = !isActiveAndEnabled;
            ApplyVisibility();
            if (changed && !_initializing && Model != null && isActiveAndEnabled)
            {
                if (deferBind)
                    RebindNextUpdateAsync(Model, root).Forget();
                else
                    BindCurrentTree(Model).Forget();
            }
        }

        private async UniTaskVoid RebindNextUpdateAsync(TViewModel model, VisualElement expectedRoot)
        {
            // Defer rebinding out of UIElementsRuntimeUtility.PreUpdatePanelRenderers so
            // OnInitializeToolkit cannot mutate PanelRenderer registrations during enumeration.
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (this == null || IsTerminated || !isActiveAndEnabled || !ReferenceEquals(_root, expectedRoot))
                return;
            await BindCurrentTree(model);
        }

        private void RegisterPointerGuard(VisualElement root)
        {
            if (root == null || ReferenceEquals(_guardedRoot, root))
                return;
            UnregisterPointerGuard();
            _guardedRoot = root;
            _hasPointerHover = false;
            _pressedPointerMask = 0;
            root.RegisterCallback<PointerEnterEvent>(OnRootPointerEnter, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerMoveEvent>(OnRootPointerMove, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerLeaveEvent>(OnRootPointerLeave, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerDownEvent>(OnRootPointerDown, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerUpEvent>(OnRootPointerUp, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerCancelEvent>(OnRootPointerCancel, TrickleDown.TrickleDown);
            root.RegisterCallback(OnRootClick, TrickleDown.TrickleDown);
            root.RegisterCallback(OnRootSubmit, TrickleDown.TrickleDown);
        }

        private void UnregisterPointerGuard()
        {
            if (_guardedRoot == null)
                return;
            try
            {
                _guardedRoot.UnregisterCallback<PointerEnterEvent>(OnRootPointerEnter, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback<PointerMoveEvent>(OnRootPointerMove, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback<PointerLeaveEvent>(OnRootPointerLeave, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback<PointerDownEvent>(OnRootPointerDown, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback<PointerUpEvent>(OnRootPointerUp, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback<PointerCancelEvent>(OnRootPointerCancel, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback(OnRootClick, TrickleDown.TrickleDown);
                _guardedRoot.UnregisterCallback(OnRootSubmit, TrickleDown.TrickleDown);
            }
            catch (InvalidOperationException)
            {
                // Native element resources were already released during panel reload/cleanup.
            }
            _guardedRoot = null;
            _hasPointerHover = false;
            _pressedPointerMask = 0;
        }

        private void OnRootPointerEnter(PointerEnterEvent _) => _hasPointerHover = true;

        private void OnRootPointerMove(PointerMoveEvent _) => _hasPointerHover = true;

        private void OnRootPointerLeave(PointerLeaveEvent evt)
        {
            if (ReferenceEquals(evt.target, _guardedRoot))
                _hasPointerHover = false;
        }

        private void OnRootPointerDown(PointerDownEvent evt)
        {
            UiToolkitPointerDispatchGuard.Mark();
            _hasPointerHover = true;
            _pressedPointerMask |= PointerBit(evt.pointerId);
        }

        private void OnRootPointerUp(PointerUpEvent evt)
        {
            UiToolkitPointerDispatchGuard.Mark();
            _pressedPointerMask &= ~PointerBit(evt.pointerId);
        }

        private void OnRootPointerCancel(PointerCancelEvent evt)
        {
            UiToolkitPointerDispatchGuard.Mark();
            _pressedPointerMask &= ~PointerBit(evt.pointerId);
        }

        private static int PointerBit(int pointerId) =>
            pointerId is >= 0 and < 31 ? 1 << pointerId : 1 << 30;

        private void ReleaseLivePointerAndFocusState()
        {
            var root = _root;
            if (root == null)
                return;

            try
            {
                var panel = root.panel;
                if (panel == null)
                    return;

                if (panel.focusController?.focusedElement is VisualElement focused &&
                    (ReferenceEquals(focused, root) || root.Contains(focused)))
                    focused.Blur();
                root.Blur();

                for (var pointerId = 0; pointerId < PointerId.maxPointers; pointerId++)
                {
                    if (panel.GetCapturingElement(pointerId) is VisualElement capturing &&
                        (ReferenceEquals(capturing, root) || root.Contains(capturing)))
                        capturing.ReleasePointer(pointerId);
                }
            }
            catch (InvalidOperationException)
            {
                // Native element resources were already released during panel reload/cleanup.
            }
        }

        private void ApplyVisibility()
        {
            var readyToShow = Model == null || (_boundRoot != null && ReferenceEquals(_boundRoot, _root));
            var active = _requestedVisible && !_suspended && !_parked && readyToShow;
            var acceptsInput = active && acceptInput && _stackAllowsInput && Status.CurrentValue != ViewStatus.Hiding;
            if (_content != null)
            {
                try
                {
                    if (!active)
                    {
                        // Keep _layoutWarmed intact while parked so unparking reveals synchronously in 0 frames.
                        if (!_parked)
                            _layoutWarmed = false;
                        _revealing = false;
                        _revealVersion++;
                        _content.style.visibility = StyleKeyword.Null;
                        _content.EnableInClassList(HiddenClassName, true);
                    }
                    else
                    {
                        var wasHidden = _content.ClassListContains(HiddenClassName);
                        _content.EnableInClassList(HiddenClassName, false);
                        // Keep the newly shown tree invisible for one layout + TMP render tick so
                        // layout, ScrollView focus, and TMP outlines settle without a 1-2 frame flash.
                        // Resident unparked trees that are already warmed reveal immediately on this frame.
                        if (UseLayoutWarmup && Application.isPlaying && Model != null && !_layoutWarmed)
                        {
                            _content.style.visibility = Visibility.Hidden;
                            if (!_revealing)
                            {
                                _revealing = true;
                                var version = ++_revealVersion;
                                _firstVisibleTcs ??= new UniTaskCompletionSource();
                                RevealAfterLayoutAsync(_content, version).Forget();
                            }
                        }
                        else
                        {
                            _layoutWarmed = true;
                            _revealing = false;
                            _content.style.visibility = StyleKeyword.Null;
                            CompleteFirstVisible();
                            UiToolkitPerfTrace.CompleteOpen(this);
                            UiToolkitViewEvents.NotifyFirstVisible(this);
                        }
                    }
                }
                catch (InvalidOperationException) { }
            }
            if (_root != null)
            {
                try
                {
                    if (!UiToolkitPerfTrace.EnableStep1Optimizations || _appliedAcceptsInput != acceptsInput)
                    {
                        var touched = 0;
                        ApplyPickingMode(_root, acceptsInput, ref touched);
                        _appliedAcceptsInput = acceptsInput;
                        UiToolkitPerfTrace.RecordPickingWalk(this, touched);
                    }
                    if (IgnoreRootPicking)
                    {
                        // PanelRenderer can insert a full-screen template container above the authored content.
                        // Only those host elements are transparent to input; authored children keep their modes.
                        for (var host = _content?.parent; host != null; host = host.parent)
                        {
                            host.pickingMode = PickingMode.Ignore;
                            if (ReferenceEquals(host, _root)) break;
                        }
                        _root.pickingMode = PickingMode.Ignore;
                    }
                }
                catch (InvalidOperationException) { }
            }
        }

        private async UniTaskVoid RevealAfterLayoutAsync(VisualElement content, int version)
        {
            var warmupTicks = UiToolkitPerfTrace.NowTicks();
            // Yield across one Update cycle (layout + GeometryChangedEvent + scheduled ToolkitTmpText.Render),
            // then reveal right before rendering in PreLateUpdate.
            await UniTask.Yield(PlayerLoopTiming.Update);
            await UniTask.Yield(PlayerLoopTiming.PreLateUpdate);
            if (this == null || IsTerminated || _revealVersion != version || !ReferenceEquals(_content, content))
            {
                if (!_revealing)
                    CompleteFirstVisible();
                return;
            }
            _revealing = false;
            _layoutWarmed = true;
            try { content.style.visibility = StyleKeyword.Null; }
            catch (InvalidOperationException) { }
            UiToolkitPerfTrace.RecordWarmup(this, UiToolkitPerfTrace.ElapsedMs(warmupTicks));
            UiToolkitPerfTrace.CompleteOpen(this);
            UiToolkitViewEvents.NotifyFirstVisible(this);
            CompleteFirstVisible();
        }

        private void ApplyPickingMode(VisualElement element, bool acceptsInput, ref int touched)
        {
            touched++;
            if (!_sourcePickingModes.TryGetValue(element, out var sourceMode))
            {
                sourceMode = element.pickingMode;
                _sourcePickingModes.Add(element, sourceMode);
            }
            element.pickingMode = acceptsInput ? sourceMode : PickingMode.Ignore;
            for (var index = 0; index < element.hierarchy.childCount; index++)
                ApplyPickingMode(element.hierarchy.ElementAt(index), acceptsInput, ref touched);
        }

        private void RestorePickingModes()
        {
            foreach (var source in _sourcePickingModes)
            {
                if (source.Key != null)
                {
                    try { source.Key.pickingMode = source.Value; }
                    catch (InvalidOperationException) { }
                }
            }
            _sourcePickingModes.Clear();
            _pickingRoot = null;
            _appliedAcceptsInput = null;
        }

        private InvalidOperationException Error(string reason) =>
            new($"UITK view '{ViewId}' on '{name}': {reason}.");
    }
}
