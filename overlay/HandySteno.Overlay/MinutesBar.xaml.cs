using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Who keeps the minutes, where the text goes, and the menu that changes it at once.</summary>
public partial class MinutesBar : UserControl
{
    private readonly App app = (App)Application.Current;
    private CallClient client = null!;
    private Action<Func<Task>> run = null!;
    private string? stateTold, routeTold;

    public MinutesBar() => InitializeComponent();

    /// <summary>The user wants to add a key or an address, or to change the limit.</summary>
    internal event Action<Button>? Connect;

    private Action? opening;

    /// <summary>The user wants to see the minutes themselves. Without a listener there is no such button.</summary>
    internal event Action? Opening
    {
        add
        {
            opening += value;
            OpenButton.Visibility = Visibility.Visible;
        }
        remove => opening -= value;
    }

    internal void ShowMeetingButton(bool visible)
    {
        OpenButton.Content = Speech.Text("minutes.show-the-minutes");
        OpenButton.ToolTip = Speech.Text("minutes.show-the-minutes-of-the-meeting");
        OpenButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Where the button is on the screen, shown for the moment if it was hidden. Null when the strip is not in view.</summary>
    internal Rect? ShownButtonBounds()
    {
        ShowMeetingButton(true);
        UpdateLayout();
        return DesktopFlight.ScreenBounds(OpenButton);
    }

    internal Rect? ButtonBounds() => DesktopFlight.ScreenBounds(OpenButton);

    private void OpenWindow(object sender, RoutedEventArgs e) => opening?.Invoke();

    internal bool MenuOpen => Choices.IsOpen;

    internal void Use(CallClient value, Action<Func<Task>> command) => (client, run) = (value, command);

    internal void CloseMenu() => Choices.IsOpen = false;

    private MinutesStatus? Working => client.Minutes is { On: true } status ? status : null;

    internal void Draw()
    {
        var status = Working;
        var name = client.MinutesModels.FirstOrDefault(model => model.Id == status?.Provider)?.Name ?? status?.Provider ?? "";
        NameText.Text = status == null ? Speech.Text("common.minutes") : Speech.Text("minutes.minutes", name);
        // Where the minutes are not in view, their number tells more than the time of the last change.
        StateText.Text = opening != null && client.MinuteItems.Count > 0 && status?.State is null or "waiting" or "done"
            ? MinutesText.Count(client.MinuteItems.Count) : MinutesText.State(status);
        // A saved call opens with nobody working on it. Its minutes are there all the same.
        if (status == null && !client.Busy && opening == null) StateText.Text = client.MinuteItems.Count > 0 ? Speech.Text("minutes.written-earlier") : Speech.Text("minutes.not-written");
        RouteText.Visibility = status == null ? Visibility.Collapsed : Visibility.Visible;
        var trouble = status?.State is "failed" or "retrying";
        // What is wrong matters more here: nothing is being sent anyway.
        RouteText.Text = status == null ? "" : trouble && status.Error is { } error ? error.Message : MinutesText.Route(status, name);
        RouteText.TextWrapping = trouble ? TextWrapping.Wrap : TextWrapping.NoWrap;
        StateText.SetResourceReference(TextBlock.ForegroundProperty, trouble ? "Warning" : "Muted");
        if (trouble) Frame.SetResourceReference(Border.BackgroundProperty, "WarningTint");
        else Frame.ClearValue(Border.BackgroundProperty);
        Toggle.ToolTip = status?.Error?.Message;
        Toggle.IsEnabled = !client.CoreLost;
        AutomationProperties.SetName(Toggle, $"{NameText.Text}. {StateText.Text}. {RouteText.Text}");
        Announce.Changed(StateText, StateText.Text, ref stateTold);
        Announce.Changed(RouteText, RouteText.Text, ref routeTold);
    }

    // The menu

    private void OpenMenu(object sender, RoutedEventArgs e)
    {
        ShowActions();
        Choices.IsOpen = true;
    }

    /// <summary>«Составить протокол» of a ready recording.</summary>
    /// <param name="findSpeakers">Given when nobody is told apart yet: this is offered first.</param>
    internal void Compose(Func<Task>? findSpeakers)
    {
        if (findSpeakers == null) ShowActions();
        else
        {
            BeginPage(Speech.Text("minutes.the-speakers-are-not-told"));
            AddNote(Speech.Text("minutes.the-program-does-not-know"));
            AddAction(Speech.Text("common.work-out-who-speaks"), () => Do(findSpeakers), primary: true);
            AddNote(Speech.Text("minutes.when-it-is-done-choose"));
            AddAction(Speech.Text("minutes.write-without-it"), ShowActions);
        }
        Choices.IsOpen = true;
    }

    private void BeginPage(string title)
    {
        MenuItems.Children.Clear();
        (MenuItems.Parent as ScrollViewer)?.ScrollToTop(); // It stays where the page before was left.
        MenuItems.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 6),
        }.Sized("SectionSize"));
        Dispatcher.BeginInvoke(() => MenuItems.Children.OfType<Button>().FirstOrDefault(button => button.IsEnabled)?.Focus(),
            DispatcherPriority.Input);
    }

    private void ShowActions()
    {
        var status = Working;
        BeginPage(Speech.Text("minutes.who-writes-the-minutes"));
        AddChoice(Speech.Text("minutes.nobody"), Speech.Text("minutes.the-text-goes-nowhere"), status == null, () => Do(client.StopMinutesAsync));
        foreach (var model in client.MinutesModels)
        {
            var current = status?.Provider == model.Id;
            if (model.Ready)
                AddChoice(model.Name, MinutesText.Place(model), current, () => { if (current) CloseMenu(); else Choose(model); });
            else
                AddChoice(model.Name, MinutesText.Place(model), false, () => { CloseMenu(); Connect?.Invoke(Toggle); });
        }
        if (status == null) return;
        AddLine();
        if (status.Error != null) AddNote(status.Error.Message + Speech.Text("minutes.recording-and-transcribing-go-on"), "Warning");
        if (status.State == "paused")
            AddAction(Speech.Text("common.resume"), () => { if (status.Held > 0) AskAboutPause(status); else Do(() => client.ResumeMinutesAsync(false)); });
        else
        {
            AddAction(client.Busy ? Speech.Text("minutes.update-now") : Speech.Text("minutes.write-again"), () => Do(client.UpdateMinutesAsync),
                enabled: status.State is not ("updating" or "finishing" or "later"));
            if (client.Busy) AddAction(Speech.Text("common.pause"), () => Do(client.PauseMinutesAsync));
            else if (status.State is not "done") AddAction(Speech.Text("common.stop"), () => Do(client.StopMinutesAsync));
            if (status.Held > 0)
            {
                AddNote(MinutesText.Held(status.Held));
                AddAction(status.Cloud ? Speech.Text("minutes.send-this-too") : Speech.Text("minutes.include-this-too"), () => Do(() => client.ResumeMinutesAsync(true)));
            }
        }
        AddNote(MinutesText.Usage(status.Usage, status.Provider == "codex"));
        if (client.MinutesOptions != null) AddAction(Speech.Text("common.more"), ShowMore);
    }

    private void ShowMore()
    {
        if (client.MinutesOptions is not { } options) return;
        BeginPage(Speech.Text("minutes.how-to-write-the-minutes"));
        AddNote(Speech.Text("minutes.works-at-once"));
        foreach (var (seconds, name) in MinutesText.Paces)
            AddChoice(name, seconds == 120 ? Speech.Text("minutes.usual") : seconds < 120 ? Speech.Text("minutes.fresher-but-more-requests") : Speech.Text("minutes.fewer-requests"),
                options.EveryS == seconds, () => Do(() => client.TuneMinutesAsync(everyS: seconds)));
        AddLine();
        foreach (var (id, name) in MinutesText.Details)
            AddChoice(name, id switch
            {
                "short" => Speech.Text("minutes.topics-decisions-tasks-and-important"),
                "full" => Speech.Text("minutes.small-questions-too-with-reasons"),
                _ => Speech.Text("minutes.all-questions-decisions-and-tasks"),
            }, options.Detail == id, () => Do(() => client.TuneMinutesAsync(detail: id)));
        AddLine();
        AddNote(MinutesText.Month(options), options.SpentUsd == null ? "Warning" : "Muted");
        AddAction(Speech.Text("minutes.spending-limit"), () => { CloseMenu(); Connect?.Invoke(Toggle); });
        AddAction(Speech.Text("minutes.back"), ShowActions);
    }

    private void AddLine()
    {
        var line = new Border { Height = 1, Margin = new Thickness(10, 6, 10, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        MenuItems.Children.Add(line);
    }

    private void Choose(MinutesModel model)
    {
        var call = client.Id; // The choice is for this recording only.
        // Nothing leaves the computer, so there is nothing to ask.
        if (!model.Cloud)
        {
            TurnOn(model, earlier: true, call);
            return;
        }
        BeginPage(Speech.Text("minutes.send-the-text", MinutesText.To(model.Id, model.Name)));
        AddNote(model.Codex ? Speech.Text("minutes.the-text-will-be-sent")
            : Speech.Text("minutes.the-text-of-this-call", model.Address));
        AddNote(MinutesText.Warning(model), "Warning");
        if (client.Feed.Count == 0) AddAction(Speech.Text("minutes.allow-for-this-call"), () => TurnOn(model, earlier: true, call), primary: true);
        else if (client.Busy)
        {
            if (client.MinuteItems.Count > 0) AddNote(Speech.Text("minutes.the-model-will-get"));
            AddAction(Speech.Text("minutes.only-new-phrases"), () => TurnOn(model, earlier: false, call), primary: true);
            AddAction(Speech.Text("minutes.the-whole-call"), () => TurnOn(model, earlier: true, call));
        }
        else AddAction(Speech.Text("minutes.send-the-whole-conversation"), () => TurnOn(model, earlier: true, call), primary: true);
        AddAction(Speech.Text("minutes.back"), ShowActions);
    }

    private void AskAboutPause(MinutesStatus status)
    {
        BeginPage(status.Cloud ? Speech.Text("minutes.send-what-was-said-during") : Speech.Text("minutes.include-what-was-said-during"));
        AddNote(MinutesText.Held(status.Held));
        AddAction(Speech.Text("minutes.only-new-phrases"), () => Do(() => client.ResumeMinutesAsync(false)), primary: true);
        AddAction(status.Cloud ? Speech.Text("minutes.send-and-resume") : Speech.Text("minutes.include-and-resume"), () => Do(() => client.ResumeMinutesAsync(true)));
        AddAction(Speech.Text("minutes.back"), ShowActions);
    }

    private void TurnOn(MinutesModel model, bool earlier, string? call) => Do(async () =>
    {
        await client.StartMinutesAsync(MinutesRequest.For(model), earlier, call);
        app.SaveOptions(app.Options with { Minutes = model.Id });
    });

    private void Do(Func<Task> command)
    {
        CloseMenu();
        Toggle.Focus();
        run(command);
    }

    private void AddChoice(string name, string hint, bool current, Action action)
    {
        var words = new StackPanel { Margin = new Thickness(0, 5, 0, 5) };
        words.Children.Add(new TextBlock { Text = name, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal });
        var small = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap }.Sized("NoteSize");
        small.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        words.Children.Add(small);
        var check = new Path
        {
            Style = (Style)FindResource("Icon"), Data = Geometry.Parse("M0,5 L4,9 12,0"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), Visibility = current ? Visibility.Visible : Visibility.Hidden,
        };
        DockPanel.SetDock(check, Dock.Right);
        var content = new DockPanel();
        content.Children.Add(check);
        content.Children.Add(words);
        var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(button, $"{name}. {hint}" + (current ? Speech.Text("minutes.selected") : ""));
        button.Click += (_, _) => action();
        MenuItems.Children.Add(button);
    }

    private void AddAction(string text, Action action, bool enabled = true, bool primary = false)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        if (primary) (button.Style, button.Margin) = ((Style)FindResource("Primary"), new Thickness(8, 6, 8, 4));
        else button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) => action();
        MenuItems.Children.Add(button);
    }

    private void AddNote(string text, string color = "Muted")
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 5, 10, 5) }.Sized("NoteSize");
        note.SetResourceReference(TextBlock.ForegroundProperty, color);
        MenuItems.Children.Add(note);
    }

    private void MenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up && Keyboard.FocusedElement is UIElement element)
            e.Handled = element.MoveFocus(new TraversalRequest(
                e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous));
        if (e.Key != Key.Escape) return;
        CloseMenu();
        Toggle.Focus();
    }
}
