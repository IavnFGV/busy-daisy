using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// A file that is still being recognised: the big sign of 72 rays, the stage in words and the last lines heard.
/// Nothing is asked here. The text that is ready can be read at once.
/// </summary>
internal sealed class FilePage : UserControl
{
    private const double SignSize = 200;
    private readonly RaySign sign = new() { Width = SignSize, Height = SignSize };
    private readonly TextBlock percent = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Sized("PageSize");
    private readonly TextBlock stage = new TextBlock { FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 18, 0, 0) }.Sized("SectionSize");
    private readonly TextBlock detail = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel heard = new() { Margin = new Thickness(0, 22, 0, 8), MaxWidth = 620 };
    private readonly Button read = new() { Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(16, 0, 16, 0) };
    private readonly Button action = new() { Margin = new Thickness(4, 0, 4, 0) };
    private readonly Button find = new() { Margin = new Thickness(4, 0, 4, 0) };
    private readonly Grid ring = new() { Width = SignSize, Height = SignSize, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly LoadingPanel loading = new()
    {
        Visibility = Visibility.Collapsed, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Center,
    };
    // The author wants the ring at once, without a pause before it.
    private const double LoadingDelayS = 0;
    private const double LoadingLeaveS = 0.7;
    private readonly DispatcherTimer loadingWait = new();
    private readonly DispatcherTimer loadingLeave = new() { Interval = TimeSpan.FromSeconds(LoadingLeaveS) };
    private long? loadingSince;
    private bool ringShown, ringLeaving;
    private CallClient client = null!;
    private FileDesk desk = null!;
    private Action<Func<Task>> run = null!;
    private FileWork? work;
    private bool finishing;

    public FilePage()
    {
        read.Style = (Style)Application.Current.FindResource("Primary");
        percent.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(stage, AutomationLiveSetting.Polite);
        ring.Children.Add(sign);
        loadingWait.Tick += (_, _) => { loadingWait.Stop(); if (!finishing && work != null) DrawLoading(); };
        loadingLeave.Tick += (_, _) => { loadingLeave.Stop(); HideRing(); };
        ring.Children.Add(percent);
        ring.RenderTransform = new MatrixTransform();
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var button in new[] { read, action, find }) buttons.Children.Add(button);
        var page = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        foreach (var part in new UIElement[] { loading, ring, stage, detail, heard, buttons }) page.Children.Add(part);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        read.Click += (_, _) => Reading?.Invoke();
        action.Click += (_, _) =>
        {
            if (work?.Call is { } call) FileBar.Do(FileText.Action(work), call, client, desk, run, this);
        };
        find.Click += (_, _) =>
        {
            if (work?.Call is { } call && FileText.CanFind(work)) FileBar.Do(FileAction.Find, call, client, desk, run, this);
        };
        FileBar.SuppressRepeats(this);
        NameParts();
        this.FollowLanguage(NameParts);
    }

    private void NameParts()
    {
        read.Content = Speech.Text("file.read-what-is-ready");
        find.Content = Speech.Text("common.locate-the-file");
        loading.Hint = Speech.Text("file.the-models-load-once");
    }

    /// <summary>The user wants to read the text that is ready.</summary>
    public event Action? Reading;

    /// <summary>For the demo: the same as pressing «Читать готовое».</summary>
    public void ReadReady() => Reading?.Invoke();

    public void Use(CallClient value, FileDesk files, Action<Func<Task>> command) => (client, desk, run) = (value, files, command);

    /// <summary>The center of the big ring and its radius, in the coordinates of another element.</summary>
    public (Point Center, double Radius)? Ring(Visual to) =>
        ring.IsVisible ? (sign.TranslatePoint(new Point(SignSize / 2, SignSize / 2), (UIElement)to), GrassUnroll.RowRadius(SignSize)) : null;

    public void Draw()
    {
        if (finishing) return;
        work = client.Id is { } id ? desk.Of(id, client.File) ?? client.File : client.File;
        if (work == null) return;
        var call = client.Busy;
        var share = Shelf.Percent(work);
        percent.Text = work.State is "running" or "paused" && share is { } p ? $"{p}%" : "";
        DrawLoading();
        stage.Text = FileText.Stage(work, call);
        detail.Text = FileText.Detail(work, call);
        detail.SetResourceReference(TextBlock.ForegroundProperty, work.State == "failed" ? "Warning" : "Muted");
        sign.State = new RaySignState
        {
            Count = 72,
            Progress = Shelf.Filled(work),
            Working = work.State == "running",
            Failed = work.State == "failed",
        };
        DrawHeard();
        read.Visibility = client.Feed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var next = FileText.Action(work);
        action.Content = FileText.Name(next);
        action.Visibility = next == FileAction.None ? Visibility.Collapsed : Visibility.Visible;
        find.Visibility = next != FileAction.Find && FileText.CanFind(work) ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(ring, string.Join(". ", new[] { stage.Text, percent.Text, detail.Text }.Where(text => text != "")));
    }

    /// <summary>The loading ring of the call start stands in the middle while the models load, at once.</summary>
    private void DrawLoading()
    {
        if (work == null) return;
        // The core sends model stages only when the models are not in memory: then the ring shows at once.
        if (work.Stage == "loading" && work.State is ("running" or "waiting") && work.Stages is { Count: > 0 })
        {
            loadingLeave.Stop();
            if (ringLeaving) (ringLeaving, loading.Ring.Endless) = (false, true);
            if (ringShown)
            {
                DrawStages();
                return;
            }
            loadingSince ??= Stopwatch.GetTimestamp();
            var left = LoadingDelayS - Stopwatch.GetElapsedTime(loadingSince.Value).TotalSeconds;
            if (left > 0)
            {
                loadingWait.Interval = TimeSpan.FromSeconds(left);
                loadingWait.Start();
                return;
            }
            ringShown = true;
            loading.Ring.Share = 0;
            loading.Visibility = Visibility.Visible;
            foreach (var part in new UIElement[] { ring, stage, detail, heard }) part.Visibility = Visibility.Collapsed;
            DrawStages();
            return;
        }
        loadingSince = null;
        loadingWait.Stop();
        if (!ringShown || ringLeaving) return;
        // Loading is over: the ring gathers into the sign, then gives way to the content.
        ringLeaving = true;
        loading.Ring.Endless = false;
        loading.Complete();
        if (RayMotion.Current.Allows(RayRole.Morph)) loadingLeave.Start();
        else HideRing();
    }

    private void HideRing()
    {
        (ringShown, ringLeaving, loadingSince) = (false, false, null);
        loadingWait.Stop();
        loadingLeave.Stop();
        loading.Visibility = Visibility.Collapsed;
        ring.Visibility = stage.Visibility = detail.Visibility = Visibility.Visible;
        DrawHeard();
    }

    /// <summary>A row for each model, as at the start of a call. Without them the tail just goes round.</summary>
    private void DrawStages()
    {
        var stages = work?.Stages;
        loading.Ring.Endless = stages is not { Count: > 0 };
        if (stages is { Count: > 0 }) loading.Draw(stages);
        else loading.Label.Text = "";
    }

    /// <summary>The last three lines, older ones paler, as in the mock-up.</summary>
    private void DrawHeard()
    {
        var lines = client.Feed.Where(row => row.Part.Text.Trim() != "").TakeLast(3).Select(row => row.Part.Text.Trim()).ToList();
        heard.Visibility = lines.Count > 0 && !ringShown ? Visibility.Visible : Visibility.Collapsed;
        while (heard.Children.Count < lines.Count)
        {
            var line = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
            line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            heard.Children.Add(line);
        }
        while (heard.Children.Count > lines.Count) heard.Children.RemoveAt(heard.Children.Count - 1);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = (TextBlock)heard.Children[i];
            line.Text = lines[i];
            line.Opacity = 1 - .3 * (lines.Count - 1 - i);
        }
    }

    /// <summary>The file is ready: the sign takes the colors of who spoke and gathers its rays.</summary>
    public void Finish(IReadOnlyList<RaySpeakerPart> speakers)
    {
        finishing = true;
        HideRing();
        percent.Text = "";
        stage.Text = Speech.Text("common.done");
        detail.Text = "";
        foreach (var button in new[] { read, action, find }) button.Visibility = Visibility.Collapsed;
        sign.State = new RaySignState { Count = 72, Speakers = speakers, Gather = true };
    }

    public void Reset()
    {
        finishing = false;
        HideRing();
    }

    /// <summary>The ring comes out of the row of the list and grows to its place.</summary>
    public void FlyFrom(Point center, double radius, Visual from)
    {
        if (!RayMotion.Current.Allows(RayRole.Morph) || !ring.IsVisible) return;
        var here = ring.TranslatePoint(new Point(SignSize / 2, SignSize / 2), (UIElement)from);
        var scale = radius / GrassUnroll.RowRadius(SignSize);
        var start = new Matrix();
        start.ScaleAt(scale, scale, SignSize / 2, SignSize / 2);
        start.Translate(center.X - here.X, center.Y - here.Y);
        var animation = new MatrixAnimation(start, Matrix.Identity, TimeSpan.FromSeconds(MotionTimings.Seconds("file-fly")))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        ring.RenderTransform.BeginAnimation(MatrixTransform.MatrixProperty, animation);
    }

    /// <summary>WPF has no animation of matrices: this one moves and scales in a straight line.</summary>
    private sealed class MatrixAnimation : MatrixAnimationBase
    {
        private readonly Matrix from, to;

        public MatrixAnimation(Matrix from, Matrix to, TimeSpan duration) => (this.from, this.to, Duration) = (from, to, duration);

        public IEasingFunction? EasingFunction { get; init; }

        protected override Matrix GetCurrentValueCore(Matrix origin, Matrix destination, AnimationClock clock)
        {
            var t = clock.CurrentProgress ?? 1;
            if (EasingFunction != null) t = EasingFunction.Ease(t);
            return new Matrix(Mix(from.M11, to.M11, t), 0, 0, Mix(from.M22, to.M22, t), Mix(from.OffsetX, to.OffsetX, t), Mix(from.OffsetY, to.OffsetY, t));
        }

        private static double Mix(double a, double b, double t) => a + (b - a) * t;

        protected override Freezable CreateInstanceCore() => new MatrixAnimation(from, to, Duration.TimeSpan) { EasingFunction = EasingFunction };
    }
}
