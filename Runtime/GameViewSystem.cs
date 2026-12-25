using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly]

namespace UniGame.UiSystem.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using Cysharp.Threading.Tasks;
    using UniGame.Runtime.DataFlow;
    using UniModules.UniGame.UiSystem.Runtime;
    using Core.Runtime;
    using Core.Runtime.Extension;
    using R3;
    using UniCore.Runtime.ProfilerTools;
    using UniGame.Runtime.Utils;
    using Context.Runtime;
    using ViewSystem.Runtime;
    using UnityEngine;
    using ViewSystem.Runtime.Binding;

    [Serializable]
    public class GameViewSystem : IGameViewSystem
    {
        public static readonly string ScreenType = ViewType.Screen.ToStringFromCache();
        public static readonly string WindowType = ViewType.Window.ToStringFromCache();
        public static readonly string OverlayType = ViewType.Overlay.ToStringFromCache();
        public static readonly string NoneType = ViewType.None.ToStringFromCache();

        public static IEnumerable<string> DefaultTypes
        {
            get
            {
                yield return ScreenType;
                yield return WindowType;
                yield return OverlayType;
                yield return NoneType;
            }
        }

        public static IGameViewSystem ViewSystem { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void Reset()
        {
            ViewSystem = null;
        }

        #region private fields

        private LifeTime _lifeTime = new();

        private IViewFactory _viewFactory;
        private IViewLayoutContainer _viewLayouts;
        private IViewFlowController _flowController;
        private IViewModelResolver _viewModelResolver;
        private IViewModelTypeMap _modelTypeMap;
        private IContext _defaultContext;
        private IViewBinderProcessor _viewBinderProcessor;
        private Subject<IView> _viewCreatedSubject;
        private HashSet<IView> _views = new();
        
        #endregion

        public GameViewSystem(
            IViewFactory viewFactory,
            IViewLayoutContainer viewLayouts,
            IViewFlowController flowController,
            IViewModelResolver viewModelResolver,
            IViewModelTypeMap modelTypeMap)
        {
            ViewSystem = this;

            _viewBinderProcessor = new ViewBinderProcessor();
            _viewCreatedSubject = new Subject<IView>().AddTo(LifeTime);
            _defaultContext = new EntityContext();

            _viewFactory = viewFactory;
            _viewLayouts = viewLayouts;
            _flowController = flowController;
            _viewModelResolver = viewModelResolver;
            _modelTypeMap = modelTypeMap;

            _flowController.Activate(_viewLayouts);
        }

        public IViewModelTypeMap ModelTypeMap => _modelTypeMap;

        public ILifeTime LifeTime => _lifeTime;

        /// <summary>
        /// reactive views stream
        /// </summary>
        public Observable<IView> ViewCreated => _viewCreatedSubject;


        #region public methods

        /// <summary>
        /// terminate game view system lifetime
        /// </summary>
        public void Dispose() => _lifeTime.Terminate();

        #region IViewModelProvider api

        public bool IsValid(Type modelType) => _viewModelResolver.IsValid(modelType);

        public async UniTask<IViewModel> CreateViewModel(IContext context, Type modelType)
        {
            if (_viewModelResolver == null)
                return null;

            return await _viewModelResolver.CreateViewModel(context, modelType);
        }

        #endregion

        #region ui system api

        public Observable<TView> ObserveView<TView>()
            where TView : class, IView
        {
            var observable = _viewCreatedSubject.OfType<IView, TView>();
            var view = GetView<TView>();
            
            observable = view == null
                ? observable
                : observable.Merge(Observable.Return(view));
            
            return observable;
        }

        public async UniTask<IView> Create(IViewModel viewModel,
            Type viewType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var view = await Create(viewModel, viewType.Name, skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }

        /// <summary>
        /// 111
        /// </summary>
        public async UniTask<IView> Create(
            IViewModel viewModel,
            string viewType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var view = await CreateView(viewModel, viewType,string.Empty, skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }

        public async UniTask<IView> Create(
            Type viewType,
            Transform parent = null,
            string skinTag = "",
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var view = await CreateView(viewType, skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }

        public async UniTask<IView> Open(string viewType, string layout,
            string skinTag = "",
            string viewName = null)
        {
            var view = await CreateView<IView>(viewType, layout, skinTag, viewName);
            await view.ShowAsync();
            return view;
        }

        public async UniTask<IView> OpenWindow(string viewType, string skinTag = "", string viewName = null)
        {
            return await Open(viewType, WindowType, skinTag, viewName);
        }

        public async UniTask<IView> OpenScreen(string viewType, string skinTag = "", string viewName = null)
        {
            return await Open(viewType, ScreenType, skinTag, viewName);
        }

        public async UniTask<IView> OpenOverlay(string viewType, string skinTag = "",
            string viewName = null)
        {
            return await Open(viewType, OverlayType, skinTag, viewName);
        }

        public async UniTask<IView> CreateWindow(string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewType, WindowType, skinTag, viewName);
        }

        public async UniTask<IView> CreateScreen(string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewType, ScreenType, skinTag, viewName);
        }

        public async UniTask<IView> CreateOverlay(string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewType, OverlayType, skinTag, viewName);
        }

        public async UniTask<IView> OpenWindow(IViewModel viewModel, string viewType, string skinTag = "",
            string viewName = null)
        {
            var view = await OpenView(viewModel, viewType, WindowType, skinTag, viewName);
            return view;
        }

        public async UniTask<IView> OpenScreen(IViewModel viewModel, string viewType, string skinTag = "",
            string viewName = null)
        {
            var view = await OpenView(viewModel, viewType, ScreenType, skinTag, viewName);
            return view;
        }

        public async UniTask<IView> OpenOverlay(IViewModel viewModel, string viewType, string skinTag = "",
            string viewName = null)
        {
            var view = await OpenView(viewModel, viewType, OverlayType, skinTag, viewName);
            return view;
        }

        public async UniTask<IView> OpenView(IViewModel viewModel, string viewType, string layout, string skinTag = "",
            string viewName = null)
        {
            var view = await CreateView(viewModel, viewType,layout, skinTag, null, viewName, stayWorld: false, ownerLifeTime:null);
            view.Show();
            return view;
        }

        public async UniTask<IView> CreateWindow(IViewModel viewModel, string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewModel, viewType, WindowType, skinTag, viewName);
        }

        public async UniTask<IView> CreateScreen(IViewModel viewModel, string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewModel, viewType, ScreenType, skinTag, viewName);
        }

        public async UniTask<IView> CreateOverlay(IViewModel viewModel, string viewType, string skinTag = "", string viewName = null)
        {
            return await CreateView<IView>(viewModel, viewType, OverlayType, skinTag, viewName);
        }

        public T GetView<T>() where T : class, IView
        {
            return GetView(typeof(T)) as T;
        }

        public IView GetView(Type viewType)
        {
            foreach (var controller in _viewLayouts.Layouts)
            {
                var v = controller.Get(viewType);
                if (v != null)
                    return v;
            }
            return null;
        }
        
        public IEnumerable<T> GetViews<T>() where T : class, IView
        {
            foreach (var controller in _viewLayouts.Layouts)
            {
                var v = controller.GetAll<T>();
                foreach (var item in v)
                {
                    yield return item;
                }
            }
        }

        #endregion

        #region layout container api

        public IReadOnlyViewLayout this[ViewType type] => _viewLayouts[type];

        public IEnumerable<IViewLayout> Layouts => _viewLayouts.Layouts;

        public bool HasLayout(string id)
        {
            return _viewLayouts.HasLayout(id);
        }

        public bool RegisterLayout(string id, IViewLayout layout)
        {
            return _viewLayouts.RegisterLayout(id, layout);
        }

        public bool RemoveLayout(string id)
        {
            return _viewLayouts.RemoveLayout(id);
        }

        public IViewLayout GetLayout(ViewType type) => _viewLayouts.GetLayout(type);

        public IViewLayout GetLayout(string id) => _viewLayouts.GetLayout(id);

        #endregion

        public void CloseAll()
        {
            _viewLayouts.CloseAll();
        }

        public void CloseAll(string id)
        {
            _viewLayouts.GetLayout(id)?.CloseAll();
        }

        public void CloseAll(ViewType viewType)
        {
            _viewLayouts.GetLayout(viewType)?.CloseAll();
        }

        /// <summary>
        /// create new view item element
        /// </summary>
        public async UniTask<IView> CreateView(
            IViewModel viewModel,
            string viewType,
            string layoutType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var layout = _viewLayouts.GetLayout(layoutType);
            if (layout != null)
            {            
                var intentResult = layout.Intent(viewType);
                if (intentResult.stopPropagation) return intentResult.view;
                parent ??= layout.Layout;
                ownerLifeTime ??= layout.LifeTime;
            }
            
            var lifeTime = ownerLifeTime ?? LifeTime;
            if (lifeTime.IsTerminated)
                return DummyView.Create();

            var failed = false;
            IView view = null;
            var traceStartTicks = UiToolkit.UiToolkitPerfTrace.NowTicks();
            var traceStartFrame = Time.frameCount;

            try
            {
                var viewResult = await _viewFactory
                    .Create(viewType, skinTag, parent, viewName, stayWorld, activateOnCreate)
                    .AttachExternalCancellation(LifeTime.Token)
                    .SuppressCancellationThrow();

                failed = viewResult.IsCanceled;
                view = viewResult.Result;
            }
            catch (Exception e)
            {
                GameLog.LogError(e);
                failed = true;
            }

            if (failed)
            {
                GameLog.LogError($"ViewSystem: Try Create view with type: {viewType} | skin:{skinTag} | parent: {parent}: name: {viewName} FAILED");
                Destroy(view);
                return DummyView.Create();
            }

            if (view is UiToolkit.IUiToolkitView && view is UnityEngine.Object unityView)
            {
                UiToolkit.UiToolkitPerfTrace.BeginOpen(
                    unityView,
                    viewType,
                    traceStartTicks,
                    traceStartFrame,
                    UiToolkit.UiToolkitPerfTrace.ElapsedMs(traceStartTicks));
            }

            await InitializeView(view,viewModel,layout);

            return view;
        }

        /// <summary>
        /// 111
        /// </summary>
        public async UniTask<IView> CreateView(
            IViewModel viewModel,
            Type viewType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var view = await CreateView(viewModel, viewType.Name, string.Empty,skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }


        public async UniTask<IView> CreateView(
            Type viewType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var view = await CreateView(viewType.Name, skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }

        public async UniTask<IView> CreateView(
            string viewType,
            string skinTag = "",
            Transform parent = null,
            string viewName = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var model = await CreateViewModel(viewType);
            var view = await Create(model, viewType, skinTag, parent, viewName, stayWorld, ownerLifeTime, activateOnCreate);
            return view;
        }

        public async UniTask<IViewModel> CreateViewModel(string viewType)
        {
            var modelType = ModelTypeMap.GetViewModelType(viewType);
            var model = await CreateViewModel(_defaultContext, modelType);
            return model;
        }

        /// <summary>
        /// create new view element
        /// </summary>
        public async UniTask<T> CreateView<T>(
            IViewModel viewModel,
            string skinTag = "",
            Transform parent = null,
            bool stayWorld = false,
            ILifeTime ownerLifeTime = null)
            where T : class, IView
        {
            var view = await CreateView(viewModel, typeof(T), skinTag, parent, string.Empty, stayWorld, ownerLifeTime) as T;
            return view;
        }


        public async UniTask<IView> Create(
            string viewType,
            ViewType layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            return await Create(viewType, layoutType.ToStringFromCache(), skinTag, viewName, ownerLifeTime, activateOnCreate);
        }

        public async UniTask<IView> Create(
            string viewType,
            string layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null,
            bool activateOnCreate = true)
        {
            var model = await CreateViewModel(viewType);
            var view = await CreateView(model, viewType,layoutType, skinTag, null, viewName,  false, ownerLifeTime, activateOnCreate);
            return view;
        }

        #endregion


        #region private methods

        private async UniTask<T> CreateView<T>(
            string viewType,
            string layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null)
            where T : class, IView
        {
            var viewModel = await CreateViewModel(viewType);

            var view = await CreateView<T>(viewModel, viewType, layoutType, skinTag, viewName, ownerLifeTime);
            return view;
        }

        private async UniTask<T> CreateView<T>(
            Type viewType,
            ViewType layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null)
            where T : class, IView
        {
            var view = await Create(viewType.Name, layoutType, skinTag, viewName, ownerLifeTime);

            if (view is T resultView) return resultView;

            //wrong view requested type is mismatch
            view?.Close();
            return null;
        }

        private async UniTask<T> CreateView<T>(
            IViewModel viewModel,
            Type viewType,
            string layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null)
            where T : class, IView
        {
            var view = await CreateView<T>(viewModel, viewType.Name, layoutType, skinTag, viewName, ownerLifeTime);
            return view;
        }

        /// <summary>
        /// create view on target controller
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private async UniTask<T> CreateView<T>(
            IViewModel viewModel,
            string viewType,
            string layoutType,
            string skinTag = "",
            string viewName = null,
            ILifeTime ownerLifeTime = null)
            where T : class, IView
        {
            var view = await CreateView(viewModel, viewType,layoutType, skinTag, null, viewName,  false, ownerLifeTime);
            return view as T;
        }

        /// <summary>
        /// Initialize View with model data
        /// </summary>
        public async UniTask<T> InitializeView<T>(T view, IViewModel viewModel, IViewLayout layout)
            where T : IView
        {
            if (view == null || view.GameObject == null)
                return view;

            if (view is ILayoutItem factoryView)
                factoryView.BindLayout(this);

            // Prepare the per-view runtime PanelSettings before Initialize so UiToolkitView binds once
            // on its final panel instead of binding on the source panel and reloading again on layout.Push.
            layout ??= GetLayout(string.Empty);
            var targetLayout = layout is WindowStackControllers.ViewSystemLayoutComponent layoutComponent
                ? layoutComponent.LayoutController
                : layout;
            if (targetLayout is ViewLayout viewLayout && view is UiToolkit.IUiToolkitView)
            {
                var prepTicks = UiToolkit.UiToolkitPerfTrace.NowTicks();
                viewLayout.PrepareToolkitView(view);
                if (view is UnityEngine.Object unityView)
                    UiToolkit.UiToolkitPerfTrace.RecordPreparePanel(unityView, UiToolkit.UiToolkitPerfTrace.ElapsedMs(prepTicks));
            }

            await view.Initialize(viewModel);

            // Async content loading can finish after a parent destroyed this nested view.
            if (view.GameObject == null || view.IsTerminated) return view;

            //_viewBinderProcessor.Bind(view, viewModel);

            //destroy view when lifetime terminated
            var viewLifeTime = view.ViewLifeTime;
            
            viewLifeTime.AddCleanUpAction(view,static x => Destroy(x));

            //register into default layout
            try
            {
                layout?.Push(view);
            }
            catch
            {
                view.Destroy();
                throw;
            }

            //fire view data
            _viewCreatedSubject.OnNext(view);
            
            return view;
        }

        private static void Destroy(IView view)
        {
            if (view == null) return;

            // If Destroy is triggered while a UITK pointer/click EventDispatcherGate is open or a pointer
            // still hovers/presses the view, hide visually immediately and defer PanelRenderer deactivation
            // across one EventSystem.Update() cycle so PointerLeaveEvent finishes on live elements.
            if (view is UiToolkit.IUiToolkitView toolkit &&
                UiToolkit.UiToolkitPointerDispatchGuard.ShouldDeferTeardown(toolkit))
            {
                toolkit.SetVisible(false);
                DeferredDestroyAsync(view).Forget();
                return;
            }

            DestroyImmediateCore(view);
        }

        private static async UniTaskVoid DeferredDestroyAsync(IView view)
        {
            await UniTask.Yield(PlayerLoopTiming.Update);
            await UniTask.Yield(PlayerLoopTiming.LastPreLateUpdate);
            DestroyImmediateCore(view);
        }

        private static void DestroyImmediateCore(IView view)
        {
            if (view == null) return;

            view.Destroy();
            
            var asset = view as Component;
            if (asset == null) return;

            if (view.GameObject != null)
                view.GameObject.SetActive(false);

            var target = asset.gameObject;
            target.DespawnNextFrame();
        }

        #endregion
    }
}
