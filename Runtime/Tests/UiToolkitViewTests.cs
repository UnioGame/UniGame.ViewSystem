#if UNITY_6000_5_OR_NEWER
namespace UniGame.UiSystem.Runtime.UiToolkit.Tests
{
    using System.Collections;
    using Cysharp.Threading.Tasks;
    using NUnit.Framework;
    using UniGame.UiSystem.Runtime;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using UniModules.UniGame.UiSystem.Runtime;

    public sealed class UiToolkitViewTests
    {
        private const string VisualTreePath = "Assets/Game.Content/Ui/WorldspaceUIToolkit/BarkView.uxml";
        private const string PanelSettingsPath = "Assets/Game.Content/Ui/_Settings/UIDefaultPanelSettings-Worldspace.asset";

        [Test]
        public void BindingActionsAreReleasedExactlyOnce()
        {
            var gameObject = new GameObject("UITK binding lifetime test");
            try
            {
                var view = gameObject.AddComponent<UiToolkitEditModeTestView>();
                var released = 0;
                for (var cycle = 0; cycle < 20; cycle++)
                {
                    view.AddUnbind(() => released++);
                    view.ClearBindings();
                    view.ClearBindings();
                    Assert.That(released, Is.EqualTo(cycle + 1));
                }
            }
            finally { Object.DestroyImmediate(gameObject); }
        }

        [Test]
        public void MixedOrderAdapterKeepsBuiltInLayersInSeparateRangesAndRestoresSources()
        {
            var sourcePanel = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(sourcePanel, Is.Not.Null);

            var toolkitObject = new GameObject("Layer order PanelRenderer test", typeof(RectTransform));
            var canvasObject = new GameObject("Layer order Canvas test", typeof(RectTransform));
            var renderer = toolkitObject.AddComponent<PanelRenderer>();
            renderer.panelSettings = sourcePanel;
            renderer.sortingOrder = 7;
            var canvas = canvasObject.AddComponent<Canvas>();
            canvas.sortingOrder = 17;
            var toolkitAdapter = toolkitObject.AddComponent<UiToolkitMixedOrderAdapter>();
            var canvasAdapter = canvasObject.AddComponent<UiToolkitMixedOrderAdapter>();

            try
            {
                var layers = new[] { ViewType.Screen, ViewType.Window, ViewType.Overlay };
                var bases = new[] { 125, 350, 575 };
                for (var index = 0; index < layers.Length; index++)
                {
                    toolkitAdapter.Apply(0, true, layers[index], bases[index]);
                    canvasAdapter.Apply(99, true, layers[index], bases[index]);
                    Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(bases[index]));
                    Assert.That(renderer.sortingOrder, Is.EqualTo(bases[index]));
                    Assert.That(canvas.sortingOrder, Is.EqualTo(bases[index] + 99));
                }

                Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                    toolkitAdapter.Apply(100, true, ViewType.Screen, bases[0]));
                Assert.That(renderer.sortingOrder, Is.EqualTo(575));

                toolkitAdapter.Apply(1, true, ViewType.Window, bases[1]);
                toolkitAdapter.SetRequestedOrder(10);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(360));
                Assert.That(renderer.sortingOrder, Is.EqualTo(360));
                toolkitAdapter.Apply(2, true, ViewType.Window, bases[1]);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(360));
                toolkitAdapter.SetRequestedOrder(0);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(350));
                Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                    toolkitAdapter.SetRequestedOrder(100));
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(350));
                toolkitAdapter.ClearRequestedOrder();
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(352));
                Assert.That(renderer.sortingOrder, Is.EqualTo(352));
                Assert.That(toolkitAdapter.CurrentStackIndex, Is.EqualTo(2));

                toolkitAdapter.Apply(2, true, ViewType.Window, 400);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(402));
                Assert.That(renderer.sortingOrder, Is.EqualTo(402));

                toolkitAdapter.Release();
                canvasAdapter.Release();
                Assert.That(renderer.panelSettings, Is.SameAs(sourcePanel));
                Assert.That(renderer.sortingOrder, Is.EqualTo(7));
                Assert.That(canvas.sortingOrder, Is.EqualTo(17));
                Assert.That(canvas.overrideSorting, Is.False);

                Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                    toolkitAdapter.SetRequestedOrder(100000));
                toolkitAdapter.SetRequestedOrder(12);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(12));
                Assert.That(renderer.sortingOrder, Is.EqualTo(12));
                toolkitAdapter.ClearRequestedOrder();
                Assert.That(renderer.panelSettings, Is.SameAs(sourcePanel));
                Assert.That(renderer.sortingOrder, Is.EqualTo(7));
                toolkitAdapter.Apply(2, true);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(20));
                Assert.That(renderer.sortingOrder, Is.EqualTo(7));
            }
            finally
            {
                toolkitAdapter.Release();
                canvasAdapter.Release();
                Object.DestroyImmediate(toolkitObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void MixedStackPresenterUsesItsLayoutLayer()
        {
            var sourcePanel = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(sourcePanel, Is.Not.Null);
            var gameObject = new GameObject("Layered ViewLayout test", typeof(RectTransform));
            var layoutObject = new GameObject("Layout Canvas test", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 575;
            var renderer = gameObject.AddComponent<PanelRenderer>();
            renderer.panelSettings = sourcePanel;
            var view = gameObject.AddComponent<UiToolkitEditModeTestView>();
            var layout = new ViewLayout { LayerType = ViewType.Overlay, LayoutCanvas = layoutCanvas };

            try
            {
                layout.Push(view);
                Assert.That(renderer.panelSettings.sortingOrder, Is.EqualTo(575));
                Assert.That(renderer.sortingOrder, Is.EqualTo(575));
                layout.Dispose();
                Assert.That(renderer.panelSettings, Is.SameAs(sourcePanel));
            }
            finally
            {
                layout.Dispose();
                Object.DestroyImmediate(gameObject);
                Object.DestroyImmediate(layoutObject);
            }
        }

        [Test]
        public void MixedOrderAdapterAddsNestedCanvasAndRaycasterForCanvaslessUguiViewAndCleansUp()
        {
            var sourcePanel = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(sourcePanel, Is.Not.Null);
            var layoutObject = new GameObject("Window Layout Canvas test", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 200;
            layoutCanvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal;
            layoutObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            var toolkitObject = new GameObject("Toolkit window", typeof(RectTransform));
            toolkitObject.transform.SetParent(layoutObject.transform, false);
            var renderer = toolkitObject.AddComponent<PanelRenderer>();
            renderer.panelSettings = sourcePanel;
            var toolkitView = toolkitObject.AddComponent<UiToolkitEditModeTestView>();

            var uguiObject = new GameObject("Canvasless uGUI confirm window", typeof(RectTransform));
            uguiObject.transform.SetParent(layoutObject.transform, false);
            var uguiView = uguiObject.AddComponent<CanvasEditModeTestView>();

            var layout = new ViewLayout { LayerType = ViewType.Window, LayoutCanvas = layoutCanvas };
            try
            {
                layout.Push(toolkitView);
                layout.Push(uguiView);

                Assert.That(toolkitObject.GetComponent<Canvas>(), Is.Null);
                var addedCanvas = uguiObject.GetComponent<Canvas>();
                Assert.That(addedCanvas, Is.Not.Null);
                Assert.That(addedCanvas.overrideSorting, Is.True);
                Assert.That(addedCanvas.sortingOrder, Is.EqualTo(201));
                Assert.That(addedCanvas.additionalShaderChannels, Is.EqualTo(layoutCanvas.additionalShaderChannels));
                Assert.That(uguiObject.GetComponent<UnityEngine.UI.GraphicRaycaster>(), Is.Not.Null);
                Assert.That(uguiObject.GetComponent<CanvasGroup>(), Is.Not.Null);

                layout.Dispose();

                Assert.That(uguiObject.GetComponent<UnityEngine.UI.GraphicRaycaster>(), Is.Null);
                Assert.That(uguiObject.GetComponent<Canvas>(), Is.Null);
                Assert.That(uguiObject.GetComponent<CanvasGroup>(), Is.Null);
                Assert.That(renderer.panelSettings, Is.SameAs(sourcePanel));
            }
            finally
            {
                layout.Dispose();
                Object.DestroyImmediate(uguiObject);
                Object.DestroyImmediate(toolkitObject);
                Object.DestroyImmediate(layoutObject);
            }
        }

        [Test]
        public void StackedToolkitViewsShareLayerPanelWithoutCloningAcrossRequestedOrders()
        {
            var sharedPanel = CreateShareablePanel(200);
            var layoutObject = new GameObject("Shared Windows Layout", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 200;

            var firstObject = new GameObject("First shared UITK window", typeof(RectTransform));
            var secondObject = new GameObject("Second shared UITK window", typeof(RectTransform));
            firstObject.transform.SetParent(layoutObject.transform, false);
            secondObject.transform.SetParent(layoutObject.transform, false);

            var firstRenderer = firstObject.AddComponent<PanelRenderer>();
            var secondRenderer = secondObject.AddComponent<PanelRenderer>();
            firstRenderer.panelSettings = sharedPanel;
            secondRenderer.panelSettings = sharedPanel;
            var firstView = firstObject.AddComponent<UiToolkitEditModeTestView>();
            var secondView = secondObject.AddComponent<UiToolkitEditModeTestView>();

            var layout = new ViewLayout
            {
                LayerType = ViewType.Window,
                LayoutCanvas = layoutCanvas,
                SharedToolkitPanel = sharedPanel,
            };

            try
            {
                InvokePrepareToolkitView(layout, firstView);
                layout.Push(firstView);
                InvokePrepareToolkitView(layout, secondView);
                layout.Push(secondView);

                Assert.That(firstRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(secondRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(firstRenderer.sortingOrder, Is.EqualTo(200));
                Assert.That(secondRenderer.sortingOrder, Is.EqualTo(201));

                firstObject.GetComponent<UiToolkitMixedOrderAdapter>().SetRequestedOrder(5);
                Assert.That(firstRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(secondRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(firstRenderer.sortingOrder, Is.EqualTo(205));
                Assert.That(secondRenderer.sortingOrder, Is.EqualTo(201));

                firstObject.GetComponent<UiToolkitMixedOrderAdapter>().ClearRequestedOrder();
                Assert.That(firstRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(firstRenderer.sortingOrder, Is.EqualTo(200));

                layout.Dispose();
                Assert.That(sharedPanel != null, Is.True);
                Assert.That(firstRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(secondRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(firstRenderer.sortingOrder, Is.EqualTo(0));
                Assert.That(secondRenderer.sortingOrder, Is.EqualTo(0));
            }
            finally
            {
                layout.Dispose();
                Object.DestroyImmediate(firstObject);
                Object.DestroyImmediate(secondObject);
                Object.DestroyImmediate(layoutObject);
                Object.DestroyImmediate(sharedPanel);
            }
        }

        [Test]
        public void MixedStackClonesOnlyToolkitViewAboveUguiAndRestoresSharedPanelOnClose()
        {
            var sharedPanel = CreateShareablePanel(200);
            var layoutObject = new GameObject("Mixed Shared Windows Layout", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 200;
            layoutObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            var bottomObject = new GameObject("UITK Bottom", typeof(RectTransform));
            var midObject = new GameObject("uGUI Mid", typeof(RectTransform));
            var topObject = new GameObject("UITK Top", typeof(RectTransform));
            bottomObject.transform.SetParent(layoutObject.transform, false);
            midObject.transform.SetParent(layoutObject.transform, false);
            topObject.transform.SetParent(layoutObject.transform, false);

            var bottomRenderer = bottomObject.AddComponent<PanelRenderer>();
            bottomRenderer.panelSettings = sharedPanel;
            var bottomView = bottomObject.AddComponent<UiToolkitEditModeTestView>();

            var midCanvas = midObject.AddComponent<Canvas>();
            midCanvas.sortingOrder = 0;
            var midView = midObject.AddComponent<CanvasEditModeTestView>();

            var topRenderer = topObject.AddComponent<PanelRenderer>();
            topRenderer.panelSettings = sharedPanel;
            var topView = topObject.AddComponent<UiToolkitEditModeTestView>();

            var layout = new ViewLayout
            {
                LayerType = ViewType.Window,
                LayoutCanvas = layoutCanvas,
                SharedToolkitPanel = sharedPanel,
            };

            try
            {
                InvokePrepareToolkitView(layout, bottomView);
                layout.Push(bottomView);
                layout.Push(midView);
                InvokePrepareToolkitView(layout, topView);
                layout.Push(topView);

                Assert.That(bottomRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(bottomRenderer.sortingOrder, Is.EqualTo(200));
                Assert.That(midCanvas.sortingOrder, Is.EqualTo(201));
                Assert.That(topRenderer.panelSettings, Is.Not.SameAs(sharedPanel));
                Assert.That(topRenderer.panelSettings.sortingOrder, Is.EqualTo(202));
                Assert.That(topRenderer.sortingOrder, Is.EqualTo(202));

                var isolatedClone = topRenderer.panelSettings;
                layout.Close(midView);

                Assert.That(bottomRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(topRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(topRenderer.sortingOrder, Is.EqualTo(201));
                Assert.That(isolatedClone == null, Is.True);
                Assert.That(sharedPanel != null, Is.True);

                layout.Dispose();
                Assert.That(sharedPanel != null, Is.True);
                Assert.That(bottomRenderer.panelSettings, Is.SameAs(sharedPanel));
                Assert.That(topRenderer.panelSettings, Is.SameAs(sharedPanel));
            }
            finally
            {
                layout.Dispose();
                Object.DestroyImmediate(bottomObject);
                Object.DestroyImmediate(midObject);
                Object.DestroyImmediate(topObject);
                Object.DestroyImmediate(layoutObject);
                Object.DestroyImmediate(sharedPanel);
            }
        }

        private static void InvokePrepareToolkitView(ViewLayout layout, UniGame.ViewSystem.Runtime.IView view)
        {
            var method = typeof(ViewLayout).GetMethod(
                "PrepareToolkitView",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            method.Invoke(layout, new object[] { view });
        }

        private static PanelSettings CreateShareablePanel(int sortingOrder)
        {
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.renderMode = PanelRenderMode.ScreenSpaceOverlay;
            panel.targetTexture = null;
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(540, 960);
            panel.screenMatchMode = PanelScreenMatchMode.Expand;
            panel.sortingOrder = sortingOrder;
            panel.clearColor = false;
            panel.clearDepthStencil = true;
            return panel;
        }

        [UnityTest]
        public IEnumerator MixedStackPresenterAllowsInputForViewsWithEqualHighestOrder()
        {
            var sourcePanel = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(sourcePanel, Is.Not.Null);
            var hostObject = new GameObject("Mixed stack host", typeof(RectTransform));
            var firstObject = new GameObject("First tied window", typeof(RectTransform));
            var secondObject = new GameObject("Second tied window", typeof(RectTransform));
            var renderer = hostObject.AddComponent<PanelRenderer>();
            renderer.panelSettings = sourcePanel;
            var host = hostObject.AddComponent<UiToolkitEditModeTestView>();
            var firstCanvas = firstObject.AddComponent<Canvas>();
            var secondCanvas = secondObject.AddComponent<Canvas>();
            var first = firstObject.AddComponent<CanvasEditModeTestView>();
            var second = secondObject.AddComponent<CanvasEditModeTestView>();
            var layoutObject = new GameObject("Window Layout Canvas test", typeof(RectTransform));
            var layoutCanvas = layoutObject.AddComponent<Canvas>();
            layoutCanvas.sortingOrder = 350;
            var layout = new ViewLayout { LayerType = ViewType.Window, LayoutCanvas = layoutCanvas };

            try
            {
                yield return first.Initialize(new EmptyViewModel()).ToCoroutine();
                yield return second.Initialize(new EmptyViewModel()).ToCoroutine();
                layout.Push(host);
                layout.Push(first);
                layout.Push(second);
                yield return first.ShowAsync().ToCoroutine();
                yield return second.ShowAsync().ToCoroutine();
                firstObject.GetComponent<UiToolkitMixedOrderAdapter>().SetRequestedOrder(2);

                Assert.That(firstCanvas.sortingOrder, Is.EqualTo(352));
                Assert.That(secondCanvas.sortingOrder, Is.EqualTo(352));
                Assert.That(firstObject.GetComponent<CanvasGroup>().blocksRaycasts, Is.True);
                Assert.That(secondObject.GetComponent<CanvasGroup>().blocksRaycasts, Is.True);
            }
            finally
            {
                layout.Dispose();
                Object.DestroyImmediate(hostObject);
                Object.DestroyImmediate(firstObject);
                Object.DestroyImmediate(secondObject);
                Object.DestroyImmediate(layoutObject);
            }
        }

        [UnityTest]
        public IEnumerator PanelRendererIsSupportedAsNonInteractiveWorldspaceHost() =>
            VerifyPanelRenderer().ToCoroutine();

        [UnityTest]
        public IEnumerator PassthroughRootKeepsItsButtonsInteractive() => VerifyPassthroughRoot().ToCoroutine();

        private static async UniTask VerifyPassthroughRoot()
        {
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            var gameObject = new GameObject("UITK passthrough root test");
            gameObject.SetActive(false);
            var renderer = gameObject.AddComponent<PanelRenderer>();
            renderer.visualTreeAsset = tree;
            renderer.panelSettings = panelSettings;
            renderer.worldSpaceSizeMode = WorldSpaceSizeMode.Dynamic;
            var view = gameObject.AddComponent<UiToolkitPassthroughTestView>();
            try
            {
                gameObject.SetActive(true);
                await view.Initialize(new EmptyViewModel());
                var button = new Button();
                view.Root.Q<VisualElement>(className: UiToolkitEditModeTestView.ContentClassName).Add(button);
                view.SetVisible(true);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                var content = view.Root.Q<VisualElement>(className: UiToolkitEditModeTestView.ContentClassName);
                for (var parent = content.parent; parent != null; parent = parent.parent)
                {
                    Assert.That(parent.pickingMode, Is.EqualTo(PickingMode.Ignore));
                    if (ReferenceEquals(parent, view.Root)) break;
                }
                Assert.That(button.pickingMode, Is.EqualTo(PickingMode.Position));
                view.SetStackInputAllowed(false);
                Assert.That(button.pickingMode, Is.EqualTo(PickingMode.Ignore));
                view.SetStackInputAllowed(true);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(button.pickingMode, Is.EqualTo(PickingMode.Position));
            }
            finally { Object.DestroyImmediate(gameObject); }
        }

        [Test]
        public void SetParked_RestoresAcceptInputAndRenderingOnDisableAndUnpark()
        {
            var gameObject = new GameObject("UITK Park Restore Test");
            var renderer = gameObject.AddComponent<PanelRenderer>();
            var view = gameObject.AddComponent<UiToolkitEditModeTestView>();
            try
            {
                view.acceptInput = true;
                view.SetParked(true);
                Assert.That(view.IsParked, Is.True);
                Assert.That(view.AcceptInput, Is.False);
                Assert.That(renderer.forceRenderingOff, Is.True);

                // Disabling a parked pooled view must clear parked state and restore acceptInput + rendering.
                gameObject.SetActive(false);
                Assert.That(view.IsParked, Is.False);
                Assert.That(view.AcceptInput, Is.True);
                Assert.That(renderer.forceRenderingOff, Is.False);

                // A non-interactive view (like Gate with acceptInput=false) preserves acceptInput=false across park/unpark.
                gameObject.SetActive(true);
                view.acceptInput = false;
                view.SetParked(true);
                view.SetParked(false);
                Assert.That(view.IsParked, Is.False);
                Assert.That(view.AcceptInput, Is.False);
                Assert.That(renderer.forceRenderingOff, Is.False);
            }
            finally { Object.DestroyImmediate(gameObject); }
        }

        private static async UniTask VerifyPanelRenderer()
        {
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            Assert.That(tree, Is.Not.Null);
            Assert.That(panelSettings, Is.Not.Null);

            var gameObject = new GameObject("UITK PanelRenderer view test");
            gameObject.SetActive(false);
            var renderer = gameObject.AddComponent<PanelRenderer>();
            renderer.visualTreeAsset = tree;
            renderer.panelSettings = panelSettings;
            renderer.worldSpaceSizeMode = WorldSpaceSizeMode.Dynamic;
            var view = gameObject.AddComponent<UiToolkitEditModeTestView>();
            view.acceptInput = false;
            try
            {
                gameObject.SetActive(true);
                await view.Initialize(new EmptyViewModel());
                Assert.That(view.HasActiveHost, Is.True);
                Assert.That(view.IsToolkitReady, Is.True);
                Assert.That(view.Root.pickingMode, Is.EqualTo(PickingMode.Ignore));
                var content = view.Root.Q<VisualElement>(className: UiToolkitEditModeTestView.ContentClassName);
                Assert.That(content.ClassListContains(UiToolkitEditModeTestView.HiddenClassName), Is.True);
                view.SetVisible(true);
                Assert.That(content.ClassListContains(UiToolkitEditModeTestView.HiddenClassName), Is.False);
                view.SetVisible(false);
                Assert.That(content.ClassListContains(UiToolkitEditModeTestView.HiddenClassName), Is.True);
                Assert.That(renderer.forceRenderingOff, Is.False);
                view.Destroy();
            }
            finally { Object.DestroyImmediate(gameObject); }
        }
    }

    public sealed class UiToolkitEditModeTestView : UiToolkitView<EmptyViewModel> { }
    public sealed class UiToolkitPassthroughTestView : UiToolkitView<EmptyViewModel>
    {
        protected override bool IgnoreRootPicking => true;
    }
    public sealed class CanvasEditModeTestView : View<EmptyViewModel> { }
}
#endif
