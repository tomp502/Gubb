using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Playground.Shared;
using Silk.NET.Vulkan;

namespace Gubb.Playground;

internal sealed class VulkanCanvasSample
{
    private readonly VulkanCanvasControl _canvas;
    private readonly TextBox _notes = new() { Placeholder = "Scene notes" };
    private readonly Button _sceneButton = new("Shift");
    private readonly Button _slowButton = new("Slow: off");
    private readonly Label _details;
    private readonly bool _startClipped;
    private bool _canvasRevealed;

    internal UiRoot Root { get; } = new();

    internal VulkanCanvasSample(bool startClipped)
    {
        _startClipped = startClipped;
        int uiThread = Environment.CurrentManagedThreadId;
        _notes.Id = "vulkan-canvas-notes";
        _notes.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
        _notes.LocalStyle.Set(LayoutProperties.PaddingRight, 10d);
        _sceneButton.Id = "vulkan-canvas-shift";
        var scene = new CanvasTriangleScene(uiThread);
        _canvas = new VulkanCanvasControl(scene.Create, scene.Draw, scene.Release);
        _details = new Label
        {
            Id = "vulkan-canvas-status",
            Text = "Shift moves the triangle; Reset returns it to the starting position."
        };
        _sceneButton.Click += (_, _) =>
        {
            if (_startClipped && !_canvasRevealed)
            {
                _canvasRevealed = true;
                _sceneButton.Caption = "Shift";
                return;
            }
            bool shifted = scene.ToggleScene();
            _sceneButton.Caption = shifted ? "Reset" : "Shift";
            _details.Text = shifted ? "Triangle shifted to the right." : "Triangle returned to its starting position.";
        };
        if (_startClipped) _sceneButton.Caption = "Reveal";
        _slowButton.Click += (_, _) =>
        {
            bool slow = scene.ToggleSlowDraw();
            _slowButton.Caption = slow ? "Slow: on" : "Slow: off";
        };
        Root.AddChild(_notes);
        Root.AddChild(_sceneButton);
        Root.AddChild(_slowButton);
        Root.AddChild(_details);
        Root.AddChild(_canvas);
        Console.WriteLine($"Vulkan canvas proof UI thread: {uiThread}.");
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        const double margin = 20;
        double controlWidth = Math.Max(72, (viewport.Width - margin * 2 - 20) / 3);
        double canvasWidth = Math.Max(400, viewport.Width - margin * 2);
        double canvasHeight = Math.Max(280, viewport.Height - 112);
        double canvasX = _startClipped && !_canvasRevealed ? viewport.Right + margin : margin;
        return
        [
            new ControlPlacement(_notes, new LogicalBounds(margin, margin, controlWidth, 38)),
            new ControlPlacement(_sceneButton, new LogicalBounds(margin + controlWidth + 10, margin, controlWidth, 38)),
            new ControlPlacement(_slowButton, new LogicalBounds(margin + (controlWidth + 10) * 2, margin, controlWidth, 38)),
            new ControlPlacement(_details, new LogicalBounds(margin, 64, Math.Max(0, viewport.Width - margin * 2), 28)),
            new ControlPlacement(_canvas, new LogicalBounds(canvasX, 100, canvasWidth, canvasHeight))
        ];
    }

    internal static bool TryParseArgs(string[] args, out string frameName, out bool startClipped)
    {
        frameName = string.Empty;
        startClipped = false;
        if (args.Length == 0 || args[0] != "--vulkan-canvas") return false;
        frameName = "native";
        bool hasFrame = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--start-clipped" && !startClipped)
            {
                startClipped = true;
                continue;
            }
            if (args[i] == "--frame" && !hasFrame && i + 1 < args.Length && args[i + 1] is "native" or "gubb" or "frameless")
            {
                frameName = args[++i];
                hasFrame = true;
                continue;
            }
            frameName = string.Empty;
            startClipped = false;
            return false;
        }
        return true;
    }

    private sealed class CanvasTriangleScene(int uiThread)
    {
        private readonly HostedVulkanSample.TriangleResources _triangle = new();
        private int _shifted, _slow;
        private long _reportedGeneration = long.MinValue;

        internal bool ToggleScene()
        {
            int next = Volatile.Read(ref _shifted) == 0 ? 1 : 0;
            Interlocked.Exchange(ref _shifted, next);
            return next != 0;
        }
        internal bool ToggleSlowDraw()
        {
            int next = Volatile.Read(ref _slow) == 0 ? 1 : 0;
            Interlocked.Exchange(ref _slow, next);
            return next != 0;
        }

        internal void Create(VulkanCanvasResourceContext resources)
        {
            _triangle.Create(resources.Api, resources.Device, resources.RenderPass);
            Console.WriteLine($"Canvas resources created: UI thread {uiThread}, worker thread {Environment.CurrentManagedThreadId}, generation {resources.Generation}, pixel extent {resources.PixelSize.Width}x{resources.PixelSize.Height}.");
        }

        internal unsafe void Draw(VulkanCanvasDrawContext context)
        {
            long generation = context.Resources.Generation;
            if (Interlocked.Exchange(ref _reportedGeneration, generation) != generation)
                Console.WriteLine($"Canvas draw worker thread {Environment.CurrentManagedThreadId}; generation {generation}, pixel extent {context.Resources.PixelSize.Width}x{context.Resources.PixelSize.Height}.");

            if (Volatile.Read(ref _slow) != 0)
                context.CancellationToken.WaitHandle.WaitOne(220);
            if (context.CancellationToken.IsCancellationRequested) return;
            Extent2D size = context.Resources.PixelSize;
            if (size.Width == 0 || size.Height == 0) return;
            float width = size.Width, height = size.Height;
            float xOffset = Volatile.Read(ref _shifted) != 0 ? 0.15f : 0.05f;
            var viewport = new Viewport(width * xOffset, height * 0.08f, width * 0.8f, height * 0.84f, 0, 1);
            var scissor = new Rect2D(default, size);
            context.Resources.Api.CmdSetViewport(context.CommandBuffer, 0, 1, &viewport);
            context.Resources.Api.CmdSetScissor(context.CommandBuffer, 0, 1, &scissor);
            _triangle.Draw(context.Resources.Api, context.CommandBuffer, viewport.Width / viewport.Height);
        }

        internal void Release(VulkanCanvasReleaseContext context)
        {
            _triangle.Release(context.Resources.Api, context.Resources.Device);
            Console.WriteLine($"Canvas resources released: worker thread {Environment.CurrentManagedThreadId}, generation {context.Resources.Generation}, pixel extent {context.Resources.PixelSize.Width}x{context.Resources.PixelSize.Height}, reason {context.Reason}.");
        }
    }
}
