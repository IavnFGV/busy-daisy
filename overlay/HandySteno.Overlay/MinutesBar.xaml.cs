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
        OpenButton.Content = Speech.Of("Показать протокол", "Show the minutes");
        OpenButton.ToolTip = Speech.Of("Показать протокол встречи", "Show the minutes of the meeting");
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
        NameText.Text = status == null ? Speech.Of("Протокол", "Minutes") : Speech.Of($"Протокол: {name}", $"Minutes: {name}");
        // Where the minutes are not in view, their number tells more than the time of the last change.
        StateText.Text = opening != null && client.MinuteItems.Count > 0 && status?.State is null or "waiting" or "done"
            ? MinutesText.Count(client.MinuteItems.Count) : MinutesText.State(status);
        // A saved call opens with nobody working on it. Its minutes are there all the same.
        if (status == null && !client.Busy && opening == null) StateText.Text = client.MinuteItems.Count > 0 ? Speech.Of("Собран раньше", "Written earlier") : Speech.Of("Не собран", "Not written");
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
            BeginPage(Speech.Of("Собеседники ещё не разобраны", "The speakers are not told apart yet"));
            AddNote(Speech.Of("Программа пока не знает, кто что сказал. В протоколе не будет видно, кто задал вопрос и кто взял поручение.", "The program does not know yet who said what. The minutes will not show who asked a question and who took a task."));
            AddAction(Speech.Of("Разобрать, кто говорит", "Work out who speaks"), () => Do(findSpeakers), primary: true);
            AddNote(Speech.Of("Когда разбор закончится, снова выберите «Составить протокол».", "When it is done, choose “Write minutes” again."));
            AddAction(Speech.Of("Составить без этого", "Write without it"), ShowActions);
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
        BeginPage(Speech.Of("Кто ведёт протокол", "Who writes the minutes"));
        AddChoice(Speech.Of("Никто", "Nobody"), Speech.Of("Текст никуда не уходит", "The text goes nowhere"), status == null, () => Do(client.StopMinutesAsync));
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
        if (status.Error != null) AddNote(status.Error.Message + Speech.Of(" Запись и расшифровка идут дальше.", " Recording and transcribing go on."), "Warning");
        if (status.State == "paused")
            AddAction(Speech.Of("Продолжить", "Resume"), () => { if (status.Held > 0) AskAboutPause(status); else Do(() => client.ResumeMinutesAsync(false)); });
        else
        {
            AddAction(client.Busy ? Speech.Of("Обновить сейчас", "Update now") : Speech.Of("Собрать заново", "Write again"), () => Do(client.UpdateMinutesAsync),
                enabled: status.State is not ("updating" or "finishing" or "later"));
            if (client.Busy) AddAction(Speech.Of("Пауза", "Pause"), () => Do(client.PauseMinutesAsync));
            else if (status.State is not "done") AddAction(Speech.Of("Остановить", "Stop"), () => Do(client.StopMinutesAsync));
            if (status.Held > 0)
            {
                AddNote(MinutesText.Held(status.Held));
                AddAction(status.Cloud ? Speech.Of("Отправить и это", "Send this too") : Speech.Of("Учесть и это", "Include this too"), () => Do(() => client.ResumeMinutesAsync(true)));
            }
        }
        AddNote(MinutesText.Usage(status.Usage, status.Provider == "codex"));
        if (client.MinutesOptions != null) AddAction(Speech.Of("Ещё", "More"), ShowMore);
    }

    private void ShowMore()
    {
        if (client.MinutesOptions is not { } options) return;
        BeginPage(Speech.Of("Как вести протокол", "How to write the minutes"));
        AddNote(Speech.Of("Действует сразу и на следующие звонки.", "Works at once and for the next calls."));
        foreach (var (seconds, name) in MinutesText.Paces)
            AddChoice(name, seconds == 120 ? Speech.Of("Обычно", "Usual") : seconds < 120 ? Speech.Of("Свежее, но запросов больше", "Fresher, but more requests") : Speech.Of("Запросов меньше", "Fewer requests"),
                options.EveryS == seconds, () => Do(() => client.TuneMinutesAsync(everyS: seconds)));
        AddLine();
        foreach (var (id, name) in MinutesText.Details)
            AddChoice(name, id switch
            {
                "short" => Speech.Of("Темы, решения, поручения и важные вопросы", "Topics, decisions, tasks and important questions"),
                "full" => Speech.Of("И мелкие вопросы, с причинами и цифрами", "Small questions too, with reasons and figures"),
                _ => Speech.Of("Все вопросы, решения и поручения", "All questions, decisions and tasks"),
            }, options.Detail == id, () => Do(() => client.TuneMinutesAsync(detail: id)));
        AddLine();
        AddNote(MinutesText.Month(options), options.SpentUsd == null ? "Warning" : "Muted");
        AddAction(Speech.Of("Потолок расходов", "Spending limit"), () => { CloseMenu(); Connect?.Invoke(Toggle); });
        AddAction(Speech.Of("Назад", "Back"), ShowActions);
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
        BeginPage(Speech.Of($"Отправлять текст {MinutesText.To(model.Id, model.Name)}?", $"Send the text {MinutesText.To(model.Id, model.Name)}?"));
        AddNote(model.Codex ? Speech.Of("Текст уйдёт одним заданием, когда звонок закончится. Звук и имена, которые вы вписали, остаются на компьютере.", "The text will be sent once, when the call ends. The sound and the names you entered stay on the computer.")
            : Speech.Of($"Текст этого звонка будет уходить на {model.Address}. Звук и имена, которые вы вписали, остаются на компьютере.", $"The text of this call will be sent to {model.Address}. The sound and the names you entered stay on the computer."));
        AddNote(MinutesText.Warning(model), "Warning");
        if (client.Feed.Count == 0) AddAction(Speech.Of("Разрешить на этот звонок", "Allow for this call"), () => TurnOn(model, earlier: true, call), primary: true);
        else if (client.Busy)
        {
            if (client.MinuteItems.Count > 0) AddNote(Speech.Of("Уже собранный протокол модель получит в любом случае.", "The model will get the minutes written so far in any case."));
            AddAction(Speech.Of("Только новые реплики", "Only new phrases"), () => TurnOn(model, earlier: false, call), primary: true);
            AddAction(Speech.Of("Весь звонок, с самого начала", "The whole call from the beginning"), () => TurnOn(model, earlier: true, call));
        }
        else AddAction(Speech.Of("Отправить весь разговор", "Send the whole conversation"), () => TurnOn(model, earlier: true, call), primary: true);
        AddAction(Speech.Of("Назад", "Back"), ShowActions);
    }

    private void AskAboutPause(MinutesStatus status)
    {
        BeginPage(status.Cloud ? Speech.Of("Отправить сказанное на паузе?", "Send what was said during the pause?") : Speech.Of("Учесть сказанное на паузе?", "Include what was said during the pause?"));
        AddNote(MinutesText.Held(status.Held));
        AddAction(Speech.Of("Только новые реплики", "Only new phrases"), () => Do(() => client.ResumeMinutesAsync(false)), primary: true);
        AddAction(status.Cloud ? Speech.Of("Отправить и продолжить", "Send and resume") : Speech.Of("Учесть и продолжить", "Include and resume"), () => Do(() => client.ResumeMinutesAsync(true)));
        AddAction(Speech.Of("Назад", "Back"), ShowActions);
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
        AutomationProperties.SetName(button, $"{name}. {hint}" + (current ? Speech.Of(". Выбрано", ". Selected") : ""));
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
