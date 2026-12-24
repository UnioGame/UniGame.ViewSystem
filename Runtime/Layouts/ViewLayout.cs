namespace UniGame.UiSystem.Runtime
{
    using System.Collections.Generic;
    using System.Linq;
    using UniGame.Runtime.DataFlow;
    using UniGame.Runtime.ObjectPool;
    using UniGame.Runtime.ObjectPool.Extensions;
    using Core.Runtime;
    using ViewSystem.Runtime;
     
    using UnityEngine;
    using System;
    using ObservableCollections;
    using R3;
    using UnityEngine.Pool;
    using UnityEngine.UIElements;
    using UniGame.UiSystem.Runtime.UiToolkit;
#if UNITY_6000_5_OR_NEWER
    using PanelHost = UnityEngine.UIElements.PanelRenderer;
#else
    using PanelHost = UnityEngine.UIElements.UIDocument;
#endif
    using UniModules.UniGame.UiSystem.Runtime;

    [Serializable]
    public class ViewLayout : IViewLayout
    {
        private readonly ObservableList<IView> _views    = new();
        private readonly LifeTime        _lifeTime = new();
        private UiToolkitMixedStackPresenter _uiToolkitMixedStackPresenter;

        private readonly Subject<IView>                _onViewHidden;
        private readonly Subject<IView>                _onViewBeginHide;
        private readonly Subject<IView>                _onViewShown;
        private readonly Subject<IView>                _onViewBeginShow;
        private readonly Subject<IView>                _onViewClosed;
        private readonly Subject<Type>                 _onViewIntent;
        private readonly ReactiveProperty<IView> _activeView;

        protected IReadOnlyList<IView> Views => _views;

        /// <summary>Ordered stack snapshot for optional presentation adapters.</summary>
        public IReadOnlyList<IView> OrderedViews => _views;

        /// <summary>Raised only when stack membership or order changes.</summary>
        public event Action<IReadOnlyList<IView>> OrderChanged;

        public Transform Layout { get; protected set; }

        /// <summary>Built-in ViewSystem layer of this layout.</summary>
        public ViewType LayerType { get; set; } = ViewType.None;

        /// <summary>Canvas whose sorting order is the base for this layout's views.</summary>
        public Canvas LayoutCanvas { get; set; }

        /// <summary>Shared PanelSettings asset used by screen-space UI Toolkit views in this layout when unsplit.</summary>
        public PanelSettings SharedToolkitPanel { get; set; }

        public void RefreshMixedOrder() => _uiToolkitMixedStackPresenter?.Refresh();

        internal void PrepareToolkitView(IView view)
        {
            if (view?.GameObject == null || view.GameObject.GetComponent<PanelHost>() == null)
                return;

            var adapter = view.GameObject.GetComponent<UiToolkitMixedOrderAdapter>() ??
                          view.GameObject.AddComponent<UiToolkitMixedOrderAdapter>();
            var layered = UiToolkitMixedOrderAdapter.HasLayerRange(LayerType);
            int? layerBaseOrder = layered && LayoutCanvas != null ? LayoutCanvas.sortingOrder : null;
            var predictedIndex = _views.IndexOf(view);
            if (predictedIndex < 0)
                predictedIndex = _views.Count;

            var requiresIsolated = false;
            int? predictedOrder = null;
            if (!layered || layerBaseOrder.HasValue)
            {
                var effectiveLayer = layered ? LayerType : ViewType.None;
                if (!layered || predictedIndex < UiToolkitMixedOrderAdapter.LayerCapacity)
                {
                    predictedOrder = adapter.CalculateSortingOrder(predictedIndex, effectiveLayer, layerBaseOrder);
                    requiresIsolated = HasUguiViewBelow(predictedOrder.Value, effectiveLayer, layerBaseOrder, view);
                }
                else
                {
                    requiresIsolated = true;
                }
            }

            adapter.PreparePanel(
                layered ? LayerType : ViewType.None,
                layerBaseOrder,
                SharedToolkitPanel,
                requiresIsolated,
                predictedOrder);
        }

        internal bool HasUguiViewBelow(int targetOrder, ViewType layerType, int? layerBaseOrder, IView excludedView = null)
        {
            for (var i = 0; i < _views.Count; i++)
            {
                var existing = _views[i];
                if (existing?.GameObject == null || ReferenceEquals(existing, excludedView))
                    continue;
                if (existing.GameObject.GetComponent<PanelHost>() != null)
                    continue;
                var existingAdapter = existing.GameObject.GetComponent<UiToolkitMixedOrderAdapter>();
                var existingOrder = existingAdapter != null
                    ? existingAdapter.CalculateSortingOrder(i, layerType, layerBaseOrder)
                    : UiToolkitMixedOrderAdapter.HasLayerRange(layerType) && layerBaseOrder.HasValue
                        ? layerBaseOrder.Value + i
                        : i * UiToolkitMixedOrderAdapter.DefaultOrderStep;
                if (existingOrder < targetOrder)
                    return true;
            }

            return false;
        }

        public ILifeTime LifeTime => _lifeTime;
        
        #region IViewStatus

        public Observable<IView> OnHidden    => _onViewHidden;
        public Observable<IView> OnShown     => _onViewShown;
        public Observable<IView> OnBeginHide => _onViewBeginHide;
        public Observable<IView> OnBeginShow => _onViewBeginShow;
        public Observable<IView> OnClosed    => _onViewClosed;
        public Observable<Type>  OnIntent    => _onViewIntent;
        public ReadOnlyReactiveProperty<IView> ActiveView => _activeView;

        #endregion

        #region public methods

        public ViewLayout()
        {
            _onViewHidden    = new Subject<IView>().AddTo(LifeTime);
            _onViewBeginHide = new Subject<IView>().AddTo(LifeTime);
            _onViewShown     = new Subject<IView>().AddTo(LifeTime);
            _onViewBeginShow = new Subject<IView>().AddTo(LifeTime);
            _onViewClosed    = new Subject<IView>().AddTo(LifeTime);
            _onViewIntent    = new Subject<Type>().AddTo(LifeTime);
            _activeView = new ReactiveProperty<IView>(null).AddTo(LifeTime);

            _views.ObserveAdd().Do(e => { _activeView.Value = e.Value; }).Subscribe().AddTo(LifeTime);
            _views.ObserveRemove().Do(e =>
            {
                if (_views.Count > 0)
                    _activeView.Value = Views.Last();
                else
                    _activeView.Value = null;
            }).Subscribe().AddTo(LifeTime);
            _views.ObserveReset().Do(_ => _activeView.Value = null).Subscribe().AddTo(LifeTime);
        }

        public void Dispose()
        {
            _lifeTime.Terminate();

            var viewList = ListPool<IView>.Get();
            
            foreach (var view in _views)
            {
                if(view != null && view.GameObject!=null) 
                    viewList.Add(view);
            }

            foreach (var view in viewList)
                view?.Destroy();
            
            viewList.Despawn();
            _views.Clear();
            NotifyOrderChanged();
        }

        public bool Contains(IView view) => _views.Contains(view);

        /// <summary>Moves an already-registered view to <paramref name="targetIndex"/> in the layout stack.</summary>
        public void MoveToIndex(IView view, int targetIndex)
        {
            var current = _views.IndexOf(view);
            if (current < 0)
                return;

            targetIndex = Mathf.Clamp(targetIndex, 0, _views.Count - 1);
            if (current == targetIndex)
                return;

            _views.RemoveAt(current);
            _views.Insert(targetIndex, view);
            _activeView.Value = _views.Count > 0 ? Views.Last() : null;
            NotifyOrderChanged();
        }

        public void ApplyIntent<T>() where T : IView
        {
            _onViewIntent.OnNext(typeof(T));
        }

        public virtual LayoutIntentResult Intent(string viewKey) => new()
        {
            stopPropagation = false,
        };

        /// <summary>
        /// add view to controller
        /// </summary>
        public void Push(IView view)
        {
            if (view.IsTerminated || view.GameObject == null) return;

            if (_views.Contains(view))
            {
                return;
            }

            if (UiToolkitMixedOrderAdapter.HasLayerRange(LayerType) &&
                _views.Count >= UiToolkitMixedOrderAdapter.LayerCapacity)
                throw new InvalidOperationException(
                    $"The {LayerType} layout cannot contain more than {UiToolkitMixedOrderAdapter.LayerCapacity} views.");

            AddView(view);

            if (_uiToolkitMixedStackPresenter == null &&
                view?.GameObject != null &&
                view.GameObject.GetComponent<PanelHost>() != null)
            {
                _uiToolkitMixedStackPresenter = new UiToolkitMixedStackPresenter(this);
                _lifeTime.AddDispose(_uiToolkitMixedStackPresenter);
            }

            //custom user action on new view
            OnViewAdded(view);
        }

        public TView Get<TView>() where TView : class, IView
        {
            foreach (var view in _views)
            {
                if(view is TView targetView) return  targetView;
            }

            return default;
        }
        
        public IView Get(Type viewType) 
        {
            foreach (var view in _views)
            {
                if(view.GetType() == viewType) 
                    return  view;
            }

            return default;
        }

        /// <summary>
        /// select all view of target type into new container
        /// </summary>
        public IEnumerable<TView> GetAll<TView>() where TView : class, IView
        {
            foreach (var view in _views)
            {
                if (view is TView targetView)
                    yield return targetView;
            }
        }

        public void ShowLast()
        {
            var lastView = Views.LastOrDefault(v => v != null);
            lastView?.Show();
        }

        public void Hide<T>() where T : Component, IView
        {
            FirstViewAction<T>(x => x.Hide());
        }

        public void HideAll<T>() where T : Component, IView
        {
            AllViewsAction<T>(x => true, y => y.Hide());
        }

        public virtual void HideAll()
        {
            AllViewsAction<IView>(x => true, x => x.Hide());
        }

        public void Close<T>() where T : Component, IView
        {
            FirstViewAction<T>(x => Close(x));
        }

        public void CloseAll()
        {
            var buffer = ClassPool.Spawn<List<IView>>();
            buffer.AddRange(_views);

            _views.Clear();
            NotifyOrderChanged();
            foreach (var view in buffer)
            {
                if (view != null)
                    view.Close();
            }

            buffer.Despawn();
        }

        public bool Close(IView view)
        {
            if (view == null || !Contains(view))
                return false;

            //custom user action before cleanup view
            OnBeforeClose(view);

            view.Close();

            return true;
        }

        public virtual void Suspend()
        {
        }

        public virtual void Resume()
        {
        }

        #endregion

        #region private methods

        protected void AddView<TView>(TView view)
            where TView : class, IView
        {
            Add(view);

            // Status is available before Awake, including for hidden nested views.
            view.Status
                .TakeUntil(LifeTime.Token)
                .Subscribe((layout: this, view), static (status, state) => state.layout.ViewStatusChanged(state.view, status))
                // A model rebind restarts LifeTime while the view stays registered.
                // Keep removal notifications until the view itself is destroyed.
                .AddTo(view.ViewLifeTime);
            
            view.ViewLifeTime.AddCleanUpAction((layout: this, view), static state => state.layout.Remove(state.view));
        }

        protected void ViewStatusChanged<TView>(TView view, ViewStatus status)
            where TView : class, IView
        {
            switch (status)
            {
                case ViewStatus.Hidden:
                    _onViewHidden.OnNext(view);
                    break;
                case ViewStatus.Shown:
                    _onViewShown.OnNext(view);
                    break;
                case ViewStatus.Closed:
                    Remove(view);
                    _onViewClosed.OnNext(view);
                    break;
                case ViewStatus.Showing:
                    _onViewBeginShow.OnNext(view);
                    break;
                case ViewStatus.Hiding:
                    _onViewBeginHide.OnNext(view);
                    break;
            }

            _uiToolkitMixedStackPresenter?.Refresh();
        }

        protected virtual bool IsAnyViewActive()
        {
            return _activeView.CurrentValue != null;
        }

        protected bool Remove(IView view)
        {
            if (view == null || !Contains(view))
                return false;
            var removed = _views.Remove(view);
            if (removed) NotifyOrderChanged();
            return removed;
        }

        protected bool Add(IView view)
        {
            if (Contains(view)) return false;
            _views.Add(view);
            NotifyOrderChanged();
            return true;
        }

        private void NotifyOrderChanged() => OrderChanged?.Invoke(_views);

        private void AllViewsAction<TView>(Func<TView, bool> predicate, Action<TView> action)
            where TView : IView
        {
            for (var i = 0; i < _views.Count; i++)
            {
                var view = _views[i];
                if (view is TView targetView &&
                    predicate(targetView))
                {
                    action(targetView);
                }
            }
        }

        private void FirstViewAction<TView>(Action<TView> action)
            where TView : class, IView
        {
            if (_views.FirstOrDefault(x => x is TView) is TView view)
                action(view);
        }

        /// <summary>
        /// close view with removing from collection
        /// </summary>
        /// <param name="view"></param>
        protected void CloseSilent(IView view)
        {
            if (Remove(view))
                view.Close();
        }

        /// <summary>
        /// user defined actions triggered before any view closed
        /// </summary>
        protected virtual void OnBeforeClose(IView view)
        {
        }

        /// <summary>
        /// user defined action on new view added to layout
        /// </summary>
        protected virtual void OnViewAdded<T>(T view) where T : class, IView
        {
        }

        #endregion
    }
}
