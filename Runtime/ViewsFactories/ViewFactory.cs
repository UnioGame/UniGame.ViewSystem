using UniGame.AddressableTools.Runtime;

namespace UniGame.UiSystem.Runtime
{
    using UniGame.Runtime.ObjectPool;
    using UnityEngine;
    using UnityEngine.AddressableAssets;
    using System.Collections.Generic;
    using Cysharp.Threading.Tasks;
    using UniCore.Runtime.ProfilerTools;
    using UniGame.Runtime.ObjectPool.Extensions;
    using Common;
    using Core.Runtime;
    using UniGame.Runtime.DataFlow;
    using ViewSystem.Runtime;
    using Object = UnityEngine.Object;
    
    public class ViewFactory : IViewFactory
    {
        private AsyncLazy                      _readyStatus;
        private IViewResourceProvider          _resourceProvider;
        private LifeTime _lifeTime = new();

        public ViewFactory(AsyncLazy readyStatus, IViewResourceProvider viewResourceProvider)
        {
            _readyStatus       = readyStatus;
            _resourceProvider = viewResourceProvider;
            _resourceProvider = viewResourceProvider;
        }

        public async UniTask<IView> Create(
            string viewId,
            string skinTag = "",
            Transform parent = null,
            string viewName = "",
            bool stayWorldPosition = false,
            bool activateOnCreate = true)
        {
            await _readyStatus;

            //load view source by filter parameters
            var viewReference = await _resourceProvider.GetViewReferenceAsync(viewId, skinTag, viewName);

            if (viewReference == null)
            {
                Debug.LogError($"{nameof(UiResourceProvider)} ITEM MISSING {viewId} skin:{skinTag} viewName:{viewName}");
                return null;
            }

            var result = viewReference.View;
            var loadLifeTime = new LifeTime();
            var usePooling = viewReference.UsePooling;
            var keepInMemory = viewReference.KeepInMemory;
            var hadParent = parent != null;
            var ownershipTransferred = false;

            try
            {
                var viewResult = await Create(result, loadLifeTime, parent, stayWorldPosition, usePooling,
                    activateOnCreate: activateOnCreate);
                var view = viewResult.View;

                if (view == null)
                {
                    if (!hadParent || parent != null)
                        GameLog.LogError($"Factory {GetType().Name} View of Type {viewId} not loaded or cancelled");
                    return null;
                }

                var memoryLifeTime = viewResult.AssetLifeTime;
                if (!usePooling && keepInMemory)
                    memoryLifeTime = _lifeTime;

                memoryLifeTime.AddDispose(loadLifeTime);
                ownershipTransferred = true;
                view.SetSourceName(viewId, viewReference.ViewName);
                return view;
            }
            finally
            {
                // Failed or interrupted creation never transferred the loaded prefab to an instance.
                if (!ownershipTransferred)
                    loadLifeTime.Dispose();
            }
        }
        
        /// <summary>
        /// create view instance
        /// </summary>
        protected virtual async UniTask<ViewResult> Create(
            AssetReferenceGameObject asset,
            ILifeTime lifeTime,
            Transform parent = null,
            bool stayPosition = false,
            bool usePooling = false,
            int preloadCount = 0,
            bool activateOnCreate = true)
        {
            if (!asset.RuntimeKeyIsValid()) return new ViewResult();

            var hadParent = parent != null;
            var sourceView = await LoadAssetReferenceAsset(asset, lifeTime);

            //operation was cancelled
            if (sourceView == null || (hadParent && parent == null)) return new ViewResult();

            var viewTransform = sourceView.transform;
            var hasPool = sourceView.HasPool();

            if (usePooling && !hasPool)
                hasPool = sourceView.CreatePool(preloadCount);
            
            var takeFromPool = usePooling || hasPool;
            var isToolkitView = UiToolkit.UiToolkitPerfTrace.EnableStep1Optimizations &&
                                sourceView.GetComponent<UiToolkit.IUiToolkitView>() != null;

            GameObject gameObjectView;
            if (isToolkitView && takeFromPool && !activateOnCreate)
            {
                gameObjectView = sourceView.Spawn(false, viewTransform.position, viewTransform.rotation, parent,
                    stayPosition, setActive: false);
            }
            else
            {
                gameObjectView = takeFromPool
                    ? sourceView.Spawn(viewTransform.position, viewTransform.rotation, parent, stayPosition)
                    : Object.Instantiate(sourceView, parent, stayPosition);
            }

            if (gameObjectView == null)
            {
                return new ViewResult()
                {
                    AssetLifeTime = lifeTime,
                    Source = sourceView,
                    View = null,
                };
            }

            if (isToolkitView)
            {
                // UI Toolkit PanelRenderer does not depend on uGUI RectTransform layout restoration:
                // skip the legacy SetActive(false) -> Yield(LastPostLateUpdate) -> SetActive(true) ping-pong
                // that caused a wasted frame and an extra PanelRenderer reload on every window open.
                if (!activateOnCreate && gameObjectView.activeSelf)
                    gameObjectView.SetActive(false);
                else if (activateOnCreate && !gameObjectView.activeSelf)
                    gameObjectView.SetActive(true);
            }
            else
            {
                var isActive = gameObjectView.activeSelf;

                if (isActive)
                    gameObjectView.SetActive(false);

                RestorePrefabRectTransform(sourceView, gameObjectView, stayPosition);

                if (isActive && activateOnCreate)
                {
                    await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate, lifeTime.Token);
                    if (gameObjectView == null) return new ViewResult();
                    gameObjectView.SetActive(true);
                }
            }

            //create instance of view
            var view          = gameObjectView.GetComponent<IView>();
            var assetLifeTime = gameObjectView.GetAssetLifeTime();
            
            return new ViewResult()
            {
                Source = sourceView,
                View = view,
                AssetLifeTime = assetLifeTime
            };
        }

        private static void RestorePrefabRectTransform(
            GameObject source,
            GameObject instance,
            bool stayWorldPosition)
        {
            if (source.transform is not RectTransform sourceRect ||
                instance.transform is not RectTransform instanceRect)
                return;

            var worldPosition = instanceRect.position;
            var worldRotation = instanceRect.rotation;

            instanceRect.anchorMin = sourceRect.anchorMin;
            instanceRect.anchorMax = sourceRect.anchorMax;
            instanceRect.pivot = sourceRect.pivot;
            instanceRect.sizeDelta = sourceRect.sizeDelta;
            instanceRect.anchoredPosition3D = sourceRect.anchoredPosition3D;
            instanceRect.localRotation = sourceRect.localRotation;
            instanceRect.localScale = sourceRect.localScale;

            if (stayWorldPosition)
                instanceRect.SetPositionAndRotation(worldPosition, worldRotation);
        }

        protected virtual async UniTask<GameObject> LoadAssetReferenceAsset(AssetReferenceGameObject asset,ILifeTime lifeTime)
        {
            var guid = asset.AssetGUID;

            var loadResult = await guid.LoadAssetReferenceAsync<GameObject>(
                lifeTime,
                false,
                lifeTime.Token);
            
            return loadResult.Result;
        }


        public void Dispose() => _lifeTime.Terminate();
        
        
        public struct ViewResult
        {
            public GameObject Source;
            public IView     View;
            public ILifeTime AssetLifeTime;
        }
    }
}
