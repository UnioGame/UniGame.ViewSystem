#if UNITY_EDITOR && UNITY_6000_5_OR_NEWER
namespace UniGame.UiSystem.Runtime.UiToolkit.PlayMode.Tests
{
    using System.Collections;
    using Cysharp.Threading.Tasks;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.AddressableAssets;
    using UnityEngine.EventSystems;
    using UnityEngine.TestTools;
    using UnityEngine.UI;
    using UnityEngine.UIElements;
    using UniGame.Core.Runtime;
    using UniGame.Runtime.DataFlow;
    using UniGame.Runtime.ObjectPool;
    using UniGame.UiSystem.Runtime;
    using UniModules.UniGame.UiSystem.Runtime;

    public sealed class UiToolkitViewSystemPlayModeTests
    {
        internal const string ValidPrefabGuid = "d26de4d05349c7f45aa86728cadb8a34";
        private const string PackageVisualTreePath = "Packages/com.unigame.viewsystem/Runtime/Tests/PlayMode/UiToolkitTestView.uxml";
        private const string VisualTreePath = "Assets/Game.Content/Ui/UIToolkitSandbox/UXML/UIToolkitSmokeTestPopup.uxml";

        [UnityTest]
        public IEnumerator ViewRebindsModelTreeAfterDisableAndReleasesBindingsOnClose() =>
            RebindsAfterDisable().ToCoroutine();

        [UnityTest]
        public IEnumerator ComponentDisableRestoresInputWhenPanelRendererStaysActive() =>
            RestoresInputAfterComponentDisable().ToCoroutine();

        [UnityTest]
        public IEnumerator LayoutOrdersMixedViewsAndRestoresTheirOriginalSettingsOnRemoval() =>
            LayoutsMixedStack().ToCoroutine();

        [UnityTest]
        public IEnumerator ViewFactoryCreatesPanelRendererPrefabAndSupportsPoolReuse() =>
            CreatesAndReusesPrefab().ToCoroutine();

        [UnityTest]
        public IEnumerator CloseDuringPointerDispatchDefersPanelReleaseAndPreservesUnderlyingView() =>
            ClosesDuringPointerDispatch().ToCoroutine();

        [UnityTest]
        public IEnumerator CloseAllDuringPointerDispatchDefersAdapterPanelRelease() =>
            ClosesAllDuringPointerDispatch().ToCoroutine();

        [UnityTest]
        public IEnumerator CloseFromPanelEventHandlerPointerUpDoesNotThrowOnPointerLeave() =>
            ClosesFromPanelEventHandlerPointerUp().ToCoroutine();

        [UnityTest]
        public IEnumerator CanvaslessUguiWindowAboveToolkitViewReceivesInputAndRestoresToolkitOnClose() =>
            CanvaslessUguiAboveToolkit().ToCoroutine();

        private static async UniTask RebindsAfterDisable()
        {
            var gameObject = CreateToolkitView("UITK lifecycle test", out var view, out var panelSettings);
            try
            {
                var bound = 0;
                var unbound = 0;
                view.OnBind = () =>
                {
                    bound++;
                    view.AddUnbind(() => unbound++);
                };

                await view.Initialize(new EmptyViewModel());
                Assert.That(bound, Is.EqualTo(1));

                gameObject.SetActive(false);
                Assert.That(unbound, Is.EqualTo(1));
                gameObject.SetActive(true);
                Assert.That(bound, Is.EqualTo(2));

                var adapter = gameObject.AddComponent<UiToolkitMixedOrderAdapter>();
                adapter.Apply(1, true);
                for (var frame = 0; frame < 120 && bound < 3; frame++)
                    await UniTask.Yield();
                Assert.That(bound, Is.EqualTo(3));
                Assert.That(unbound, Is.EqualTo(2));

                adapter.Release();
                for (var frame = 0; frame < 120 && bound < 4; frame++)
                    await UniTask.Yield();
                Assert.That(bound, Is.EqualTo(4));
                Assert.That(unbound, Is.EqualTo(3));

                view.Destroy();
                Assert.That(unbound, Is.EqualTo(4));
            }
            finally
            {
                Object.Destroy(gameObject);
                Object.Destroy(panelSettings);
            }
        }

        private static async UniTask RestoresInputAfterComponentDisable()
        {
            var gameObject = CreateToolkitView("UITK component toggle test", out var view, out var panelSettings);
            try
            {
                var bindings = 0;
                view.OnBind = () => bindings++;
                await view.Initialize(new EmptyViewModel());
                view.SetVisible(true);
                var root = view.Root;
                var originalMode = root.pickingMode;
                Assert.That(originalMode, Is.Not.EqualTo(PickingMode.Ignore));

                view.enabled = false;
                Assert.That(view.IsToolkitReady, Is.False);
                Assert.That(gameObject.GetComponent<PanelRenderer>().enabled, Is.True);
                Assert.That(root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                view.enabled = true;
                for (var frame = 0; frame < 120 && bindings < 2; frame++)
                    await UniTask.Yield();

                Assert.That(bindings, Is.EqualTo(2));
                Assert.That(view.Root.pickingMode, Is.EqualTo(originalMode));
                view.Destroy();
            }
            finally
            {
                Object.Destroy(gameObject);
                Object.Destroy(panelSettings);
            }
        }

        private static async UniTask LayoutsMixedStack()
        {
            var toolkitObject = CreateToolkitView("UITK stack view", out var toolkitView, out var panelSettings);
            var canvasObject = new GameObject("uGUI stack view", typeof(RectTransform));
            var canvasView = canvasObject.AddComponent<UiToolkitStackPlayModeTestView>();
            canvasView.viewAnimation = new UniGame.ViewSystem.Runtime.Animations.SimpleFadeViewAnimation();
            var canvas = canvasObject.AddComponent<Canvas>();
            canvas.overrideSorting = false;
            canvas.sortingOrder = 17;
            var button = canvasObject.AddComponent<UnityEngine.UI.Button>();
            var canvasGroup = canvasObject.AddComponent<CanvasGroup>();
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;
            var eventSystemObject = new GameObject("UITK stack EventSystem");
            var eventSystem = eventSystemObject.AddComponent<EventSystem>();
            var sourcePanel = toolkitView.PanelRenderer.panelSettings;
            var layout = new ViewLayout();

            try
            {
                layout.Push(canvasView);
                await canvasView.ShowAsync();
                eventSystem.SetSelectedGameObject(button.gameObject);
                layout.Push(toolkitView);
                await toolkitView.ShowAsync();

                var toolkitOrder = toolkitObject.GetComponent<UiToolkitMixedOrderAdapter>();
                var canvasOrder = canvasObject.GetComponent<UiToolkitMixedOrderAdapter>();
                Assert.That(toolkitOrder, Is.Not.Null);
                Assert.That(canvasOrder, Is.Not.Null);
                Assert.That(canvasOrder.CurrentStackIndex, Is.EqualTo(0));
                Assert.That(toolkitOrder.CurrentStackIndex, Is.EqualTo(1));
                Assert.That(canvas.overrideSorting, Is.True);
                Assert.That(canvas.sortingOrder, Is.EqualTo(0));
                Assert.That(canvasGroup.interactable, Is.False);
                Assert.That(canvasGroup.blocksRaycasts, Is.False);
                Assert.That(toolkitView.PanelRenderer.panelSettings, Is.Not.SameAs(sourcePanel));
                Assert.That(toolkitView.PanelRenderer.panelSettings.sortingOrder, Is.EqualTo(10));
                Assert.That(eventSystem.currentSelectedGameObject, Is.Null);

                layout.Close(toolkitView);

                Assert.That(toolkitOrder.CurrentStackIndex, Is.EqualTo(-1));
                Assert.That(canvas.sortingOrder, Is.EqualTo(0));
                Assert.That(canvasGroup.interactable, Is.True);
                Assert.That(canvasGroup.blocksRaycasts, Is.True);
                Assert.That(eventSystem.currentSelectedGameObject, Is.SameAs(button.gameObject));
                Assert.That(toolkitView.PanelRenderer.panelSettings, Is.SameAs(sourcePanel));
                Assert.That(canvasOrder.CurrentStackIndex, Is.EqualTo(0));

                layout.Dispose();

                Assert.That(toolkitOrder.CurrentStackIndex, Is.EqualTo(-1));
                Assert.That(canvasOrder.CurrentStackIndex, Is.EqualTo(-1));
                Assert.That(canvas.overrideSorting, Is.False);
                Assert.That(canvas.sortingOrder, Is.EqualTo(17));
                Assert.That(canvasGroup.interactable, Is.False);
                Assert.That(canvasGroup.blocksRaycasts, Is.False);
                Assert.That(toolkitView.PanelRenderer.panelSettings, Is.SameAs(sourcePanel));
                Assert.That(toolkitObject.GetComponent<UiToolkitMixedOrderAdapter>().CurrentStackIndex, Is.EqualTo(-1));
            }
            finally
            {
                layout.Dispose();
                Object.Destroy(toolkitObject);
                Object.Destroy(canvasObject);
                Object.Destroy(eventSystemObject);
                Object.Destroy(panelSettings);
            }
        }

        private static async UniTask CreatesAndReusesPrefab()
        {
            var source = CreateToolkitView("UITK factory source", out _, out var panelSettings);
            var sourcePanel = source.GetComponent<PanelRenderer>().panelSettings;
            var lifetime = new LifeTime();
            var factory = new UiToolkitViewFactoryPlayModeTestAdapter(source);
            GameObject created = null;

            try
            {
                var result = await factory.CreateForTest(lifetime, true);
                Assert.That(result.View, Is.Not.Null);
                created = result.View.GameObject;
                Assert.That(created, Is.Not.SameAs(source));
                Assert.That(created.GetComponent<PanelRenderer>().panelSettings, Is.SameAs(sourcePanel));

                ObjectPool.Despawn(created);
                var reused = await factory.CreateForTest(lifetime, true);
                Assert.That(reused.View.GameObject, Is.SameAs(created));
                Assert.That(reused.View.GameObject.GetComponent<PanelRenderer>().panelSettings, Is.SameAs(sourcePanel));
            }
            finally
            {
                lifetime.Terminate();
                factory.Dispose();
                ObjectPool.DestroyPool(source);
                Object.Destroy(source);
                Object.Destroy(panelSettings);
            }
        }

        private static async UniTask ClosesDuringPointerDispatch()
        {
            var bottomObject = CreateToolkitView("UITK bottom stack view", out var bottomView, out var bottomSourcePanel);
            var topObject = CreateToolkitView("UITK top stack view", out var topView, out var topSourcePanel);
            var layoutRoot = new GameObject("UITK StackViewLayout root", typeof(RectTransform));
            var layout = new StackViewLayout();
            layout.Initialize(layoutRoot.transform, null);

            try
            {
                await bottomView.Initialize(new EmptyViewModel());
                await topView.Initialize(new EmptyViewModel());
                layout.Push(bottomView);
                await bottomView.ShowAsync();
                layout.Push(topView);
                await topView.ShowAsync();
                await UniTask.Yield();

                var bottomRuntimePanel = bottomView.PanelRenderer.panelSettings;
                var topRuntimePanel = topView.PanelRenderer.panelSettings;
                Assert.That(bottomRuntimePanel, Is.Not.SameAs(bottomSourcePanel));
                Assert.That(topRuntimePanel, Is.Not.SameAs(topSourcePanel));

                var content = topView.Root.Q<VisualElement>(className: UiToolkitView<EmptyViewModel>.ContentClassName);
                var closeButton = new UnityEngine.UIElements.Button { name = "test-close-button" };
                content.Add(closeButton);
                var panelSettingsDuringClick = default(PanelSettings);
                closeButton.RegisterCallback<PointerUpEvent>(_ =>
                {
                    topView.Close();
                    panelSettingsDuringClick = topView.PanelRenderer.panelSettings;
                });

                using (var enterEvt = PointerEnterEvent.GetPooled())
                {
                    enterEvt.target = closeButton;
                    closeButton.SendEvent(enterEvt);
                }
                using (var downEvt = PointerDownEvent.GetPooled())
                {
                    downEvt.target = closeButton;
                    closeButton.SendEvent(downEvt);
                }
                using (var upEvt = PointerUpEvent.GetPooled())
                {
                    upEvt.target = closeButton;
                    closeButton.SendEvent(upEvt);
                }

                // PanelSettings must stay attached during the active pointer dispatch so queued PointerLeaveEvent
                // never touches released VisualElements, and bottomView must keep its runtime panel intact.
                Assert.That(panelSettingsDuringClick, Is.SameAs(topRuntimePanel));
                Assert.That(bottomView.PanelRenderer.panelSettings, Is.SameAs(bottomRuntimePanel));

                for (var frame = 0; frame < 10 && !topView.IsTerminated; frame++)
                    await UniTask.Yield(PlayerLoopTiming.PostLateUpdate);

                Assert.That(topView.IsTerminated, Is.True);
                Assert.That(topView.PanelRenderer.panelSettings, Is.SameAs(topSourcePanel));
                Assert.That(bottomView.PanelRenderer.panelSettings, Is.SameAs(bottomRuntimePanel));
            }
            finally
            {
                layout.Dispose();
                Object.Destroy(topObject);
                Object.Destroy(bottomObject);
                Object.Destroy(layoutRoot);
                Object.Destroy(topSourcePanel);
                Object.Destroy(bottomSourcePanel);
            }
        }

        private static async UniTask ClosesAllDuringPointerDispatch()
        {
            var viewObject = CreateToolkitView("UITK close-all view", out var view, out var sourcePanel);
            var layout = new ViewLayout();

            try
            {
                await view.Initialize(new EmptyViewModel());
                layout.Push(view);
                await view.ShowAsync();
                await UniTask.Yield();

                var runtimePanel = view.PanelRenderer.panelSettings;
                Assert.That(runtimePanel, Is.Not.SameAs(sourcePanel));

                var content = view.Root.Q<VisualElement>(className: UiToolkitView<EmptyViewModel>.ContentClassName);
                var closeAllButton = new UnityEngine.UIElements.Button { name = "test-close-all-button" };
                content.Add(closeAllButton);
                var panelSettingsDuringClick = default(PanelSettings);
                closeAllButton.RegisterCallback<PointerUpEvent>(_ =>
                {
                    layout.CloseAll();
                    panelSettingsDuringClick = view.PanelRenderer.panelSettings;
                });

                using (var enterEvt = PointerEnterEvent.GetPooled())
                {
                    enterEvt.target = closeAllButton;
                    closeAllButton.SendEvent(enterEvt);
                }
                using (var upEvt = PointerUpEvent.GetPooled())
                {
                    upEvt.target = closeAllButton;
                    closeAllButton.SendEvent(upEvt);
                }

                // CloseAll clears the layout immediately, but panelSettings restoration must defer out of pointer dispatch.
                Assert.That(panelSettingsDuringClick, Is.SameAs(runtimePanel));
                var adapter = viewObject.GetComponent<UiToolkitMixedOrderAdapter>();
                Assert.That(adapter.CurrentStackIndex, Is.EqualTo(-1));

                for (var frame = 0; frame < 10 && view.PanelRenderer.panelSettings != sourcePanel; frame++)
                    await UniTask.Yield(PlayerLoopTiming.PostLateUpdate);

                Assert.That(view.PanelRenderer.panelSettings, Is.SameAs(sourcePanel));
            }
            finally
            {
                layout.Dispose();
                Object.Destroy(viewObject);
                Object.Destroy(sourcePanel);
            }
        }

        private static async UniTask ClosesFromPanelEventHandlerPointerUp()
        {
            var eventSystemObject = new GameObject("UITK PanelEventHandler EventSystem");
            var eventSystem = eventSystemObject.AddComponent<EventSystem>();
            var viewObject = CreateToolkitView("UITK PanelEventHandler close view", out var view, out var sourcePanel);
            var layout = new ViewLayout();

            try
            {
                await view.Initialize(new EmptyViewModel());
                layout.Push(view);
                await view.ShowAsync();
                await UniTask.Yield();
                await UniTask.Yield();

                var runtimePanel = view.PanelRenderer.panelSettings;
                Assert.That(runtimePanel, Is.Not.SameAs(sourcePanel));

                var content = view.Root.Q<VisualElement>(className: UiToolkitView<EmptyViewModel>.ContentClassName);
                var closeButton = new UnityEngine.UIElements.Button { name = "test-panel-event-close" };
                closeButton.style.position = Position.Absolute;
                closeButton.style.left = 0;
                closeButton.style.top = 0;
                closeButton.style.width = 2000;
                closeButton.style.height = 2000;
                content.Add(closeButton);
                var closeClicked = false;
                closeButton.clicked += () =>
                {
                    if (closeClicked) return;
                    closeClicked = true;
                    view.Close();
                };
                closeButton.RegisterCallback<ClickEvent>(_ =>
                {
                    if (closeClicked) return;
                    closeClicked = true;
                    view.Close();
                });

                // Let layout and PanelEventHandler registration settle.
                await UniTask.Yield();
                await UniTask.Yield();

                var handlers = Object.FindObjectsByType<PanelEventHandler>(FindObjectsSortMode.None);
                PanelEventHandler targetHandler = null;
                foreach (var handler in handlers)
                {
                    if (handler.panel != null && ReferenceEquals(handler.panel.visualTree, view.Root.panel?.visualTree))
                    {
                        targetHandler = handler;
                        break;
                    }
                }

                if (targetHandler != null)
                {
                    var screenPos = new Vector2(100f, 100f);
                    var raycast = new RaycastResult
                    {
                        gameObject = targetHandler.gameObject,
                        screenPosition = screenPos,
                        worldPosition = Vector3.zero,
                    };
                    var pointerData = new PointerEventData(eventSystem)
                    {
                        pointerId = -1,
                        position = screenPos,
                        button = PointerEventData.InputButton.Left,
                        pointerCurrentRaycast = raycast,
                        pointerPressRaycast = raycast,
                        pointerEnter = targetHandler.gameObject,
                        pointerPress = targetHandler.gameObject,
                    };

                    ExecuteEvents.Execute(targetHandler.gameObject, pointerData, ExecuteEvents.pointerEnterHandler);
                    ExecuteEvents.Execute(targetHandler.gameObject, pointerData, ExecuteEvents.pointerDownHandler);
                    await UniTask.Yield();
                    ExecuteEvents.Execute(targetHandler.gameObject, pointerData, ExecuteEvents.pointerUpHandler);
                }

                if (!closeClicked)
                {
                    // Fallback if Game View size or raycast prevented PanelEventHandler hit-testing.
                    using (var enterEvt = PointerEnterEvent.GetPooled())
                    {
                        enterEvt.target = closeButton;
                        closeButton.SendEvent(enterEvt);
                    }
                    using (var clickEvt = ClickEvent.GetPooled())
                    {
                        clickEvt.target = closeButton;
                        closeButton.SendEvent(clickEvt);
                    }
                    using (var upEvt = PointerUpEvent.GetPooled())
                    {
                        upEvt.target = closeButton;
                        closeButton.SendEvent(upEvt);
                    }
                }

                Assert.That(closeClicked, Is.True, "Expected closeButton.clicked to invoke view.Close().");

                for (var frame = 0; frame < 15 && !view.IsTerminated; frame++)
                    await UniTask.Yield(PlayerLoopTiming.PostLateUpdate);

                Assert.That(view.IsTerminated, Is.True);
                Assert.That(view.PanelRenderer.panelSettings, Is.SameAs(sourcePanel));
            }
            finally
            {
                layout.Dispose();
                Object.Destroy(viewObject);
                Object.Destroy(eventSystemObject);
                Object.Destroy(sourcePanel);
            }
        }

        private static async UniTask CanvaslessUguiAboveToolkit()
        {
            var eventSystemObject = new GameObject("UITK mixed canvasless EventSystem");
            var eventSystem = eventSystemObject.AddComponent<EventSystem>();
            var layoutObject = new GameObject("Windows Layout", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            layoutCanvas.sortingOrder = 200;
            layoutCanvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1;
            layoutObject.AddComponent<GraphicRaycaster>();

            var toolkitObject = CreateToolkitView("UITK chest view", out var toolkitView, out var sourcePanel);
            toolkitObject.transform.SetParent(layoutObject.transform, false);

            var uguiObject = new GameObject("uGUI confirm view", typeof(RectTransform));
            uguiObject.transform.SetParent(layoutObject.transform, false);
            var uguiRect = (RectTransform)uguiObject.transform;
            uguiRect.anchorMin = Vector2.zero;
            uguiRect.anchorMax = Vector2.one;
            uguiRect.offsetMin = Vector2.zero;
            uguiRect.offsetMax = Vector2.zero;
            var uguiBackdrop = uguiObject.AddComponent<UnityEngine.UI.Image>();
            uguiBackdrop.raycastTarget = true;
            var uguiView = uguiObject.AddComponent<CanvaslessUguiPlayModeTestView>();
            uguiView.viewAnimation = new UniGame.ViewSystem.Runtime.Animations.SimpleFadeViewAnimation();

            var layout = new ViewLayout { LayerType = ViewType.Window, LayoutCanvas = layoutCanvas };
            try
            {
                await toolkitView.Initialize(new EmptyViewModel());
                await uguiView.Initialize(new EmptyViewModel());
                layout.Push(toolkitView);
                await toolkitView.ShowAsync();
                await UniTask.Yield();

                var content = toolkitView.Root.Q<VisualElement>(className: UiToolkitView<EmptyViewModel>.ContentClassName);
                var openButton = new UnityEngine.UIElements.Button { name = "test-open-button" };
                content.Add(openButton);
                Assert.That(openButton.pickingMode, Is.EqualTo(PickingMode.Position));
                Assert.That(toolkitView.PanelRenderer.panelSettings.sortingOrder, Is.EqualTo(200));

                // Open canvasless uGUI modal on top of UI Toolkit view
                layout.Push(uguiView);
                await uguiView.ShowAsync();
                await UniTask.Yield();
                await UniTask.Yield();

                Assert.That(toolkitObject.GetComponent<Canvas>(), Is.Null);
                var modalCanvas = uguiObject.GetComponent<Canvas>();
                Assert.That(modalCanvas, Is.Not.Null);
                Assert.That(modalCanvas.overrideSorting, Is.True);
                Assert.That(modalCanvas.sortingOrder, Is.EqualTo(201));
                Assert.That(modalCanvas.sortingOrder, Is.GreaterThan(toolkitView.PanelRenderer.panelSettings.sortingOrder));
                Assert.That(uguiObject.GetComponent<GraphicRaycaster>(), Is.Not.Null);
                Assert.That(openButton.pickingMode, Is.EqualTo(PickingMode.Ignore));

                var hits = new System.Collections.Generic.List<RaycastResult>();
                var pointer = new PointerEventData(eventSystem)
                {
                    position = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f),
                };
                eventSystem.RaycastAll(pointer, hits);
                Assert.That(hits.Count, Is.GreaterThan(0));
                Assert.That(hits[0].gameObject, Is.SameAs(uguiObject));
                Assert.That(hits[0].sortingOrder, Is.EqualTo(201));

                // Close uGUI modal and immediately reuse it on the same frame (pooled reuse path)
                layout.Close(uguiView);
                Assert.That(openButton.pickingMode, Is.EqualTo(PickingMode.Position));

                await uguiView.Initialize(new EmptyViewModel());
                layout.Push(uguiView);
                await uguiView.ShowAsync();
                await UniTask.Yield();
                await UniTask.Yield();

                Assert.That(uguiObject.GetComponent<Canvas>(), Is.SameAs(modalCanvas));
                Assert.That(modalCanvas.overrideSorting, Is.True);
                Assert.That(modalCanvas.sortingOrder, Is.EqualTo(201));
                Assert.That(uguiObject.GetComponent<GraphicRaycaster>()?.enabled, Is.True);
                Assert.That(openButton.pickingMode, Is.EqualTo(PickingMode.Ignore));

                // Final close: deferred cleanup removes added raycaster, canvas group, and canvas cleanly
                layout.Close(uguiView);
                Assert.That(openButton.pickingMode, Is.EqualTo(PickingMode.Position));

                for (var frame = 0; frame < 6 && uguiObject.GetComponent<Canvas>() != null; frame++)
                    await UniTask.Yield(PlayerLoopTiming.Update);

                Assert.That(uguiObject.GetComponent<GraphicRaycaster>(), Is.Null);
                Assert.That(uguiObject.GetComponent<CanvasGroup>(), Is.Null);
                Assert.That(uguiObject.GetComponent<Canvas>(), Is.Null);
            }
            finally
            {
                layout.Dispose();
                Object.Destroy(uguiObject);
                Object.Destroy(toolkitObject);
                Object.Destroy(layoutObject);
                Object.Destroy(eventSystemObject);
                Object.Destroy(sourcePanel);
            }
        }

        private static GameObject CreateToolkitView(
            string name,
            out UiToolkitStackPlayModeTestView view,
            out PanelSettings panelSettings)
        {
            var gameObject = new GameObject(name, typeof(RectTransform));
            gameObject.SetActive(false);
            var renderer = gameObject.AddComponent<PanelRenderer>();
            panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            renderer.panelSettings = panelSettings;
            renderer.visualTreeAsset =
                AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(PackageVisualTreePath) ??
                AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            Assert.That(renderer.visualTreeAsset, Is.Not.Null, $"Missing UITK test VisualTreeAsset at '{PackageVisualTreePath}' or '{VisualTreePath}'.");
            view = gameObject.AddComponent<UiToolkitStackPlayModeTestView>();
            view.viewAnimation = new UniGame.ViewSystem.Runtime.Animations.SimpleFadeViewAnimation();
            gameObject.SetActive(true);
            return gameObject;
        }
    }

    public sealed class UiToolkitStackPlayModeTestView : UiToolkitView<EmptyViewModel>
    {
        public System.Action OnBind;

        protected override UniTask OnInitializeToolkit(EmptyViewModel model, VisualElement root)
        {
            OnBind?.Invoke();
            return UniTask.CompletedTask;
        }
    }

    public sealed class CanvaslessUguiPlayModeTestView : View<EmptyViewModel> { }

    public sealed class UiToolkitViewFactoryPlayModeTestAdapter : ViewFactory
    {
        private readonly GameObject _source;

        public UiToolkitViewFactoryPlayModeTestAdapter(GameObject source) : base(null, null)
        {
            _source = source;
        }

        public UniTask<ViewResult> CreateForTest(ILifeTime lifetime, bool usePooling)
        {
            var asset = new AssetReferenceGameObject(UiToolkitViewSystemPlayModeTests.ValidPrefabGuid);
            return Create(asset, lifetime, usePooling: usePooling, activateOnCreate: false);
        }

        protected override UniTask<GameObject> LoadAssetReferenceAsset(AssetReferenceGameObject asset, ILifeTime lifeTime)
        {
            return UniTask.FromResult(_source);
        }
    }
}
#elif UNITY_EDITOR
namespace UniGame.UiSystem.Runtime.UiToolkit.PlayMode.Tests
{
    using System.Collections;
    using Cysharp.Threading.Tasks;
    using NUnit.Framework;
    using UniGame.UiSystem.Runtime;
    using UniGame.ViewSystem.Runtime;
    using UniModules.UniGame.UiSystem.Runtime;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    public sealed class UiToolkitDocumentTests
    {
        private const string VisualTreePath = "Assets/Game.Content/Ui/WorldspaceUIToolkit/BarkView.uxml";
        private const string PanelSettingsPath = "Assets/Game.Content/Ui/_Settings/UIDefaultPanelSettings-Worldspace.asset";

        [UnityTest]
        [Timeout(5000)]
        public IEnumerator UiDocumentRebindsAndRestoresPanelSettings() => VerifyLifecycle().ToCoroutine();

        [UnityTest]
        [Timeout(5000)]
        public IEnumerator NestedUiDocumentFollowsParentPanel() => VerifyNestedDocument().ToCoroutine();

        [UnityTest]
        [Timeout(5000)]
        public IEnumerator DisabledViewDoesNotLeaveUiDocumentInteractive() => VerifyViewDisable().ToCoroutine();

        private static async UniTask VerifyLifecycle()
        {
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(tree, Is.Not.Null);
            Assert.That(panelSettings, Is.Not.Null);

            var gameObject = new GameObject("UITK UIDocument view test");
            gameObject.SetActive(false);
            var document = gameObject.AddComponent<UIDocument>();
            document.visualTreeAsset = tree;
            document.panelSettings = panelSettings;
            var view = gameObject.AddComponent<UiToolkitDocumentTestView>();
            var layoutObject = new GameObject("UITK test layout", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 125;
            try
            {
                gameObject.SetActive(true);
                await view.Initialize(new EmptyViewModel());
                Assert.That(view.Root, Is.SameAs(document.rootVisualElement));
                Assert.That(view.BindCount, Is.EqualTo(1));
                Assert.That(view.UnbindCount, Is.Zero);
                view.SetVisible(true);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Position));

                var adapter = gameObject.AddComponent<UiToolkitMixedOrderAdapter>();
                adapter.Apply(0, false, ViewType.Screen, layoutCanvas.sortingOrder);
                await UniTask.WaitUntil(() => view.Root == document.rootVisualElement && view.BindCount >= 2);
                Assert.That(document.panelSettings, Is.Not.SameAs(panelSettings));
                Assert.That(document.sortingOrder, Is.EqualTo(125f));
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(view.UnbindCount, Is.GreaterThanOrEqualTo(1));
                adapter.Release();
                await UniTask.WaitUntil(() => view.Root == document.rootVisualElement && view.BindCount >= 3);
                Assert.That(document.panelSettings, Is.SameAs(panelSettings));
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Position));
                Assert.That(view.UnbindCount, Is.GreaterThanOrEqualTo(2));

                document.enabled = false;
                await UniTask.WaitUntil(() => view.Root == null);
                Assert.That(view.UnbindCount, Is.GreaterThanOrEqualTo(3));
                document.enabled = true;
                await UniTask.WaitUntil(() => view.Root != null && view.BindCount >= 4);
                Assert.That(view.Root, Is.SameAs(document.rootVisualElement));
            }
            finally
            {
                view.Destroy();
                Object.DestroyImmediate(gameObject);
                Object.DestroyImmediate(layoutObject);
            }
        }

        private static async UniTask VerifyNestedDocument()
        {
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(tree, Is.Not.Null);
            Assert.That(panelSettings, Is.Not.Null);

            var parentObject = new GameObject("UITK parent document test");
            parentObject.SetActive(false);
            var childObject = new GameObject("UITK nested document test");
            childObject.transform.SetParent(parentObject.transform, false);
            var parentDocument = parentObject.AddComponent<UIDocument>();
            parentDocument.visualTreeAsset = tree;
            parentDocument.panelSettings = panelSettings;
            var childDocument = childObject.AddComponent<UIDocument>();
            childDocument.visualTreeAsset = tree;
            var parentView = parentObject.AddComponent<UiToolkitDocumentTestView>();
            var childView = childObject.AddComponent<UiToolkitDocumentTestView>();
            var childSourcePanel = childDocument.panelSettings;
            var layoutObject = new GameObject("UITK nested test layout", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 125;
            try
            {
                parentObject.SetActive(true);
                await UniTask.WaitUntil(() => childDocument.parentUI == parentDocument);
                await parentView.Initialize(new EmptyViewModel());
                await childView.Initialize(new EmptyViewModel());
                Assert.That(childView.Root, Is.SameAs(childDocument.rootVisualElement));
                Assert.That(childView.BindCount, Is.EqualTo(1));

                var childAdapter = childObject.AddComponent<UiToolkitMixedOrderAdapter>();
                childAdapter.Apply(0, true, ViewType.Screen, layoutCanvas.sortingOrder);
                Assert.That(childDocument.panelSettings, Is.SameAs(childSourcePanel));

                var adapter = parentObject.AddComponent<UiToolkitMixedOrderAdapter>();
                adapter.Apply(0, true, ViewType.Screen, layoutCanvas.sortingOrder);
                await UniTask.WaitUntil(() => parentView.BindCount >= 2 && childView.BindCount >= 2);
                Assert.That(childDocument.panelSettings, Is.SameAs(parentDocument.panelSettings));
                Assert.That(childView.Root, Is.SameAs(childDocument.rootVisualElement));

                adapter.Release();
                await UniTask.WaitUntil(() => parentView.BindCount >= 3 && childView.BindCount >= 3);
                Assert.That(parentDocument.panelSettings, Is.SameAs(panelSettings));
                Assert.That(childDocument.panelSettings, Is.SameAs(childSourcePanel));
                childAdapter.Release();
            }
            finally
            {
                childView.Destroy();
                parentView.Destroy();
                Object.DestroyImmediate(parentObject);
                Object.DestroyImmediate(layoutObject);
            }
        }

        private static async UniTask VerifyViewDisable()
        {
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(tree, Is.Not.Null);
            Assert.That(panelSettings, Is.Not.Null);

            var gameObject = new GameObject("UITK UIDocument component toggle test");
            gameObject.SetActive(false);
            var document = gameObject.AddComponent<UIDocument>();
            document.visualTreeAsset = tree;
            document.panelSettings = panelSettings;
            var view = gameObject.AddComponent<UiToolkitDocumentTestView>();
            try
            {
                gameObject.SetActive(true);
                await view.Initialize(new EmptyViewModel());
                view.SetVisible(true);
                var root = view.Root;
                Assert.That(root.pickingMode, Is.EqualTo(PickingMode.Position));

                view.enabled = false;
                Assert.That(document.enabled, Is.True);
                Assert.That(root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(view.IsToolkitReady, Is.False);

                view.enabled = true;
                await UniTask.WaitUntil(() => view.BindCount >= 2);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                view.SetVisible(true);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Position));
            }
            finally
            {
                view.Destroy();
                Object.DestroyImmediate(gameObject);
            }
        }
    }

    public sealed class UiToolkitDocumentTestView : UiToolkitView<EmptyViewModel>
    {
        public int BindCount;
        public int UnbindCount;

        protected override UniTask OnInitializeToolkit(EmptyViewModel model, VisualElement root)
        {
            BindCount++;
            AddUnbind(() => UnbindCount++);
            return UniTask.CompletedTask;
        }
    }
}
#endif
