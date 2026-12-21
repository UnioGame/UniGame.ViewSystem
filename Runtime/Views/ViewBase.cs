namespace UniGame.UiSystem.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using Cysharp.Threading.Tasks;
    using JetBrains.Annotations;
    using UniCore.Runtime.Attributes;
    using UniGame.Runtime.DataFlow;
    using UniGame.Runtime.Rx;
    using Core.Runtime;
    using R3;
    using ViewSystem.Runtime.Animations;
    using ViewSystem.Runtime.Views.Abstract;
    using ViewSystem.Runtime;
     
    using UnityEngine;
    using UnityEngine.Pool;
    using ViewSystem.Runtime.Binding;

#if ODIN_INSPECTOR
    using Sirenix.OdinInspector;
#endif
    
    public abstract class ViewBase : 
        MonoBehaviour,
        ILayoutView
    {
        public const string NullViewName = "Null";
        public const string RuntimeInfo = "runtime info";
        
        private static IViewBinderProcessor ViewBinderProcessor = new ViewBinderProcessor();
        
        #region inspector

#if ODIN_INSPECTOR
        [FoldoutGroup("animation")]
        [InlineProperty]
        [HideLabel]
#endif
        [SerializeReference]
        public IViewAnimation viewAnimation = new SimpleFadeViewAnimation();
        
        public List<ViewBase> nestedViews = new();
        
#if ODIN_INSPECTOR
        [ShowIf(nameof(IsCommandsAction))]
        [BoxGroup(RuntimeInfo)]
#endif
        [ReadOnlyValue]
        [SerializeField]
        [UsedImplicitly]
        private bool _isVisible;

        [HideInInspector]
        [ReadOnlyValue]
        [SerializeField]
        private BoolReactiveValue _isInitialized = new();

#if ODIN_INSPECTOR
        [ShowIf(nameof(IsCommandsAction))]
        [BoxGroup(RuntimeInfo)]
#endif
        [ReadOnlyValue]
        [SerializeField]
        private ViewStatus _editorViewStatus = ViewStatus.None;

        [HideInInspector]
        [ReadOnlyValue]
        [SerializeField]
        private ViewStatus _internalViewStatus = ViewStatus.None;
        
        [HideInInspector]
        [SerializeField]
        public string skinTag = string.Empty;

#if ODIN_INSPECTOR
        [FoldoutGroup("settings")]
#endif
        public string sourceName;
#if ODIN_INSPECTOR
        [FoldoutGroup("settings")]
#endif
        public string viewId;
#if ODIN_INSPECTOR
        [FoldoutGroup("settings")]
#endif
        public int viewIdHash;
        
        /// <summary>
        /// if value enabled, then model will not be updated when changed
        /// OnModelChanged not be called
        /// </summary>
        public bool enableModelUpdate = false;
        
        #endregion

        #region private fields


        private readonly LifeTime _viewLifeTime = new();
        private readonly LifeTime _progressLifeTime   = new();
        private readonly LifeTime _modelLifeTime   = new();
        private readonly Subject<IViewModel> _viewModelChanged = new();
        
        private IViewAnimation _monoAnimation;
        private RectTransform _rectTransform;
        private Transform _transform;
        private ReactiveValue<bool> _isModelChanged = new();
        private UniTask _hideTask;
        private UniTask _closeTask;
        
        /// <summary>
        /// ui element visibility status
        /// </summary>
        private readonly BoolReactiveValue _visibility = new(false);

        /// <summary>
        /// view statuses reactions
        /// </summary>
        private readonly ReactiveValue<ViewStatus> _status = new(ViewStatus.None);
        private readonly ReactiveValue<IView> _statusChanged = new();

        private IViewsLayout _viewLayout;
        private bool _isModelAttached;
        private bool _nativeLifetimeBound;
        
        protected bool IsCommandsAction => Application.isPlaying;
        
        #endregion
        
        #region public properties

        public bool IsAlive => !LifeTime.IsTerminated;
        
        public string SourceName => sourceName;
        
        public string ViewId => viewId;

        public int ViewIdHash => viewIdHash;
        
        public ReadOnlyReactiveProperty<bool> IsInitialized => _isInitialized;

        public GameObject Owner =>  this != null ? gameObject : null;
        
        public GameObject GameObject => this != null ? gameObject : null;

        public virtual Type ModelType => typeof(IViewModel);

        /// <summary>
        /// View LifeTime
        /// </summary>
        public virtual ILifeTime LifeTime => _modelLifeTime;

        public ILifeTime ModelLifeTime => _modelLifeTime;
        
        public ILifeTime ViewLifeTime  => _viewLifeTime;

        public IViewAnimation Animation { get; set; }
        
        /// <summary>
        /// view transform
        /// </summary>
        public RectTransform RectTransform => _rectTransform != null ? 
            _rectTransform:
            _rectTransform = transform as RectTransform;

        /// <summary>
        /// view transform
        /// </summary>
        public Transform Transform => _transform = _transform ? _transform : transform;
        
        /// <summary>
        /// views layout
        /// </summary>
        public virtual IViewsLayout Layout => _viewLayout ?? GameViewSystem.ViewSystem;

        public ReadOnlyReactiveProperty<ViewStatus> Status => _status;
        
        public ReadOnlyReactiveProperty<IView> StatusChanged => _statusChanged;

        /// <summary>
        /// Is View Active
        /// </summary>
        public ReadOnlyReactiveProperty<bool> IsVisible => _visibility;

        public bool IsTerminated => _viewLifeTime.IsTerminated;

        public bool IsModelAttached => _isModelAttached;

        public IViewModel ViewModel { get; private set; }
        
        public Observable<IViewModel> OnViewModelChanged => _viewModelChanged;

        #endregion public properties

        #region public methods

        /// <summary>
        /// complete view lifetime immediately
        /// </summary>
        public void Destroy()
        {
            SetInternalStatus(ViewStatus.Closed);
            SetStatus(ViewStatus.Closed);
            _modelLifeTime.Terminate();
            _viewLifeTime.Terminate();
        }

        public void BindLayout(IViewsLayout layoutProvider)
        {
            _viewLayout = layoutProvider;
        }
        
        public void NotifyModelChanged() => _isModelChanged.Value = true;

        public async UniTask<IView> BindNested(ILayoutView view, IViewModel model)
        {
            if (view == null) return this;
            
            view.BindLayout(_viewLayout);
            await view.Initialize(model);
            
            return this;
        }

        public async UniTask<IView> Initialize(IViewModel model, IViewsLayout layoutProvider)
        {
            BindLayout(layoutProvider);
            await Initialize(model);
            BindLayout(layoutProvider);

            return this;
        }

        public void SetSourceName(string id,string source)
        {
            viewId = id;
            viewIdHash = viewId.GetHashCode();
            sourceName = source;
        }

        public async UniTask<IView> Initialize(IViewModel model)
        {
            if (this == null || gameObject == null) return this;
            
            //restart view lifetime
            _modelLifeTime.Restart();
            _progressLifeTime.Restart();
            
            _isModelAttached = true;
            
            //calls one per lifetime
            if (!_isInitialized.Value) {
                InitialSetup();
            }
            
            ViewModel = model;

            _isVisible = _visibility.Value;
            
            _visibility.
                Subscribe(this,static (shown,view) => view._isVisible = shown).
                AddTo(_modelLifeTime);
            
            BindLifeTimeActions();

            Animation = SelectAnimation();
            
            PlayAnimation(_progressLifeTime).Forget();

            //initialize nested views
            await InitializeNestedViews();
            if (this == null || IsTerminated) return this;
            
            //custom initialization
            await OnInitialize(model);
            if (this == null || IsTerminated) return this;

            ViewBinderProcessor.Bind(this, model);
            
            _isInitialized.Value = true;
            _viewModelChanged.OnNext(model);

            return this;
        }

        private async UniTask InitializeNestedViews()
        {
            var nestedTasks = ListPool<UniTask>.Get();
            nestedTasks.Clear();

            foreach (var nestedView in nestedViews)
            {
                if(nestedView == null) continue;
                var task = nestedView.RegisterView(destroyCancellationToken);
                nestedTasks.Add(task);
            }

            await UniTask.WhenAll(nestedTasks).AttachExternalCancellation(destroyCancellationToken);
            
            nestedTasks.Clear();
            ListPool<UniTask>.Release(nestedTasks);
        }

        /// <summary>
        /// show active view
        /// </summary>
#if ODIN_INSPECTOR
        [Button]
        [ShowIf(nameof(IsCommandsAction))]
#endif
        public IView Show()
        {
            ShowAsync().Forget();
            return this;
        }
        
        public async UniTask<IView> ShowAsync()
        {
            if(!SetInternalStatus(ViewStatus.Shown))
                return this;
            
            await StartProgressAction(_progressLifeTime, OnShowAction)
                .AttachExternalCancellation(_progressLifeTime.Token);
            
            return this;
        }


        /// <summary>
        /// hide view without release it
        /// </summary>
#if ODIN_INSPECTOR
        [Button]
        [ShowIf(nameof(IsCommandsAction))]
#endif
        public void Hide()
        {
            if(!SetInternalStatus(ViewStatus.Hidden))
                return;
            
            if(!SetStatus(ViewStatus.Hiding))
                return;

            if(_hideTask.Status == UniTaskStatus.Pending) return;
            
            _hideTask = StartProgressAction(_progressLifeTime, OnHideAction)
                .AttachExternalCancellation(_progressLifeTime.Token);
            
            _hideTask.Forget();

        }
        
        /// <summary>
        /// end of view lifetime
        /// </summary>
#if ODIN_INSPECTOR
        [Button]
        [ShowIf(nameof(IsCommandsAction))]
#endif
        public void Close()
        {
            CloseAsync().Forget();
        }
        
        public async UniTask CloseAsync()
        {
            //if(!SetInternalStatus(ViewStatus.Closed)) return;
            if (_status.Value == ViewStatus.Hidden)
            {
                await AfterHideProgress(_progressLifeTime);
                Destroy();
                return;
            }

            if (_closeTask.Status == UniTaskStatus.Pending)
            {
                await UniTask.WaitWhile(_closeTask,x => x.Status == UniTaskStatus.Pending);
                return;
            }
            
            _closeTask =  StartProgressAction(_progressLifeTime, OnCloseAction, Destroy)
                .Preserve()
                .AttachExternalCancellation(_progressLifeTime.Token);
            
            await _closeTask;
        }
        
        public Observable<IView> SelectStatus(ViewStatus status)
        {
            return _status.
                Where(status,static (x,y) => x == y).
                Select(this,static (x,y) => y as IView);
        }

        public bool IsActive()
        {
            return isActiveAndEnabled && 
                   _status.Value is ViewStatus.Showing or ViewStatus.Shown;
        }

        #endregion public methods

        #region private methods

        protected virtual IViewAnimation SelectAnimation()
        {   
            _monoAnimation = gameObject.GetComponent<IViewAnimation>();
            return _monoAnimation ?? viewAnimation;
        }

        protected virtual UniTask OnModelChanged() => UniTask.CompletedTask;
        
        /// <summary>
        /// custom initialization methods
        /// </summary>
        protected virtual UniTask OnInitialize(IViewModel model)
        {
            return UniTask.CompletedTask;
        }
        
        /// <summary>
        /// view closing process
        /// windows auto terminated on close complete
        /// </summary>
        /// <returns></returns>
        private async UniTask OnCloseAction()
        {
            SetStatus(ViewStatus.Hiding);
            
            await OnHideProgress(_progressLifeTime);
            await AfterHideProgress(_progressLifeTime);
        }
        
        /// <summary>
        /// hide process
        /// </summary>
        private async UniTask OnHideAction()
        {
            SetStatus(ViewStatus.Hiding);
            
            //wait until user defined closing operation complete
            await OnHideProgress(_progressLifeTime);

            SetStatus(ViewStatus.Hidden);
        }
        
        /// <summary>
        /// show process
        /// </summary>
        private async UniTask OnShowAction()
        {
            if (!SetStatus(ViewStatus.Showing))
                return;

            await BeforeShowProgress(_progressLifeTime);
            await OnShowProgress(_progressLifeTime);

            SetStatus(ViewStatus.Shown);
        }

        protected bool SetStatus(ViewStatus status)
        {
            if (_viewLifeTime.IsTerminated || _internalViewStatus == ViewStatus.Closed)
            {
                _status.Value     = ViewStatus.Closed;
                _visibility.Value = false;
                return false;
            }

            switch (status)
            {
                case ViewStatus.Hidden:
                case ViewStatus.Closed:
                    _visibility.Value = false;
                    break;
                case ViewStatus.Showing:
                    _visibility.Value = true;
                    break;
                case ViewStatus.Shown:
                    _visibility.Value = true;
                    break;
            }

            _status.Value = status;

            return true;
        }

        public async UniTask PlayAnimation(ILifeTime animationLifeTime)
        {
            var animation = Animation;
            if (animation == null ||
                animation is UnityEngine.Object unityObject && unityObject == null ||
                animation.IsEnabled == false)
                return;

            await animation.PlayAnimation(this, _status.Value, animationLifeTime);
        }

        /// <summary>
        /// Runs before <see cref="OnShowProgress"/> so UITK views can finish 1-frame layout/TMP warm-up
        /// and hide any loading overlay before the appear animation begins.
        /// </summary>
        protected virtual UniTask BeforeShowProgress(ILifeTime progressLifeTime) => UniTask.CompletedTask;

        /// <summary>
        /// Runs after <see cref="OnHideProgress"/> (even when subclasses override it) so UITK views can
        /// defer panel teardown out of an active pointer/click EventDispatcherGate.
        /// </summary>
        protected virtual UniTask AfterHideProgress(ILifeTime progressLifeTime) => UniTask.CompletedTask;

        /// <summary>
        /// showing continuation
        /// </summary>
        protected virtual async UniTask OnShowProgress(ILifeTime progressLifeTime)
        {
            await PlayAnimation(progressLifeTime);
        }
        
        /// <summary>
        /// hiding continuation
        /// </summary>
        protected virtual async UniTask OnHideProgress(ILifeTime progressLifeTime)
        {
            await PlayAnimation(progressLifeTime);
        }

        private bool SetInternalStatus(ViewStatus internalStatus)
        {
            if (this == null) return false;
            if (_internalViewStatus == ViewStatus.Closed) return false;
            if(_internalViewStatus == internalStatus) return false;

            _internalViewStatus = internalStatus;

            return true;
        }

        private async UniTask StartProgressAction(
            LifeTime lifeTime,
            Func<UniTask> action,
            Action finallyAction = null)
        {
            if (lifeTime.IsTerminated) 
                return;
            
            lifeTime.Restart();

            try
            {
                if (action == null) return;
                //run animation
                var actionTask = action.Invoke();
                await actionTask.AttachExternalCancellation(lifeTime.Token);
            }
            finally
            {
                finallyAction?.Invoke();
            }
            
        }
        
        private void BindLifeTimeActions()
        {
            _isModelChanged.Value = false;

            _modelLifeTime.AddCleanUpAction(this,static x => { x.ViewModel = null; });
            _modelLifeTime.AddCleanUpAction(_progressLifeTime.Restart);
            _modelLifeTime.AddCleanUpAction(this,static x => x._isModelAttached = false);

            if (enableModelUpdate)
            {
                OnEndOfFrameCheck(_modelLifeTime.Token).Forget();
            }
            
#if UNITY_EDITOR
            _status.Subscribe(this,static (x,y) => y._editorViewStatus = x)
                .AddTo(ViewLifeTime);
#endif
        }

        private async UniTask OnEndOfFrameCheck(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate,token);
                
                if (_isModelChanged.Value)
                {
                    await OnModelChanged();
                }
                
                _isModelChanged.Value = false;
            }
        }
        
        private void InitialSetup()
        {
            _viewLifeTime.Restart();
            _isInitialized.Value = true;
            _status.Value  = ViewStatus.None;
            _internalViewStatus = ViewStatus.None;
            _modelLifeTime.AddTo(ViewLifeTime);
            _progressLifeTime.AddTo(ViewLifeTime);
            
            ViewLifeTime.AddCleanUpAction(OnViewDestroy);

            if (!_nativeLifetimeBound)
            {
                _nativeLifetimeBound = true;
                // R3 also watches destruction of GameObjects that never reached Awake.
                // Bind once per native instance so pooled/model-rebound views do not accumulate callbacks.
                Disposable.Create(this, static view => view.Destroy()).AddTo(gameObject);
            }
        }

        private void OnViewDestroy()
        {
            _isInitialized.Value = false;

            SetInternalStatus(ViewStatus.Closed);
            SetStatus(ViewStatus.Closed);
            
            ViewModel            = null;
            _viewLayout          = null;
        }

        protected void OnDisable()
        {
            OnViewDisable();
            _progressLifeTime.Restart();
        }

        protected virtual void OnDestroy() => Destroy();

        protected void Awake()
        {
            _status.Subscribe(OnViewStatus);
            _status.Subscribe(this, static (x, y) => y._statusChanged.OnNext(y));
            
            OnAwake();
        }

        protected void OnEnable()
        {
            var animation = SelectAnimation();
            animation?.PlayAnimation(this, _status.Value, _progressLifeTime);
            OnViewEnable();
        }

        protected void OnValidate() => OnViewValidate();

        protected virtual void OnViewEnable(){ }

        /// <summary>Called when Unity disables the view so optional integrations can release transient subscriptions.</summary>
        protected virtual void OnViewDisable(){ }
        
        protected virtual void OnAwake() { }
        
        protected virtual void OnViewValidate() {}

        protected virtual void OnViewStatus(ViewStatus status) { }

        #endregion
    }
}
