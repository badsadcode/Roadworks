using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Roadworks.App;
using Roadworks.Editing;
using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Tests;

/// <summary>The real window, the real pointer and key events, but no screen: nothing appears and nobody's mouse moves.</summary>
public class EditorWindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static async Task Settle(MainWindow w)
    {
        for (int i = 0; i < 600; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (w.UpToDate) break;
            await Task.Delay(20);
        }
        Assert.True(w.UpToDate, "the map never caught up with the document");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static void Click(MainWindow w, P2 p, MouseButton b = MouseButton.Left)
    {
        var at = w.Map.TranslatePoint(w.Map.ToScreen(p), w)!.Value;
        w.MouseMove(at); w.MouseDown(at, b); w.MouseUp(at, b);
    }

    private static void Drag(MainWindow w, P2 from, P2 to)
    {
        Point At(P2 p) => w.Map.TranslatePoint(w.Map.ToScreen(p), w)!.Value;
        w.MouseMove(At(from)); w.MouseDown(At(from), MouseButton.Left);
        for (int i = 1; i <= 8; i++) w.MouseMove(At(P2.Lerp(from, to, i / 8.0)));
        w.MouseUp(At(to), MouseButton.Left);
    }

    [Fact]
    public async Task Roads_can_be_drawn_moved_and_undone_with_mouse_and_keys()
    {
        bool finished = false;
        using var session = HeadlessUnitTestSession.StartNew(typeof(EditorWindowTests));
        await session.Dispatch(async () =>
        {
            var w = new MainWindow();
            w.Show();
            await Settle(w);
            var d = w.Map.Document;

            // a road, then one that ends on it
            w.Map.Focus();
            w.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.None);
            Assert.Equal(Tool.Road, w.Map.Tool);
            Click(w, new(-70, 10)); Click(w, new(0, 0)); Click(w, new(60, 12)); Click(w, new(60, 12), MouseButton.Right);
            Assert.Single(d.Recipe.Roads);
            Click(w, new(-20, -55)); Click(w, new(-25, 3.5)); w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(3, d.Recipe.Roads.Count);

            // a square, a crossing
            w.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            foreach (var p in new P2[] { new(12, 11), new(58, 20.3), new(50, 55), new(8, 50) }) Click(w, p);
            w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Single(d.Recipe.Areas);
            w.KeyPressQwerty(PhysicalKey.Digit6, RawInputModifiers.None);
            Click(w, new(30, 6));
            Assert.Single(d.Recipe.Crossings);

            // move the first end, take it back
            w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            var end = d.Recipe.Nodes.Single(n => n.At.X < -60);
            var was = end.At;
            Drag(w, end.At, end.At + new P2(0, -20));
            Assert.Equal(was.Z - 20, d.Node(end.Id)!.At.Z, 0.2);
            w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Assert.Equal(was, d.Node(end.Id)!.At);

            // the junction becomes a roundabout through the panel's own way of changing things
            d.Do(() => { var n = d.Recipe.Nodes.Single(n => d.Recipe.Roads.Count(r => r.From == n.Id || r.To == n.Id) == 3); n.Kind = NodeKind.Roundabout; });
            await Settle(w);
            Click(w, d.Recipe.Nodes.Single(n => n.Kind == NodeKind.Roundabout).At);
            await Settle(w);
            string folder = Path.Combine(RandomTests.Root(), "out");
            Directory.CreateDirectory(folder);
            using (var frame = w.CaptureRenderedFrame()!) frame.Save(Path.Combine(folder, "editor.png"));
            Assert.Empty(ResultCheck.Check(Roadbuilder.Build(d.Snapshot())));
            return finished = true; // a result, or Dispatch would hand back a task within a task and nobody would wait for this
        }, CancellationToken.None);
        Assert.True(finished);
    }
}
