using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Topics, questions, decisions and actions. A click leads to the words they come from.</summary>
public partial class MinutesView : UserControl
{
    private sealed record Person(object? Value, string Name)
    {
        public override string ToString() => Name;
    }

    private const double Columns = 520;
    private CallClient client = null!;
    private Listening listening = null!;
    private Action<Func<Task>> run = null!;
    private (IReadOnlyList<MinuteItem> Items, bool Live, bool Roomy, string? State, bool ByKind)? drawn;
    private bool drawing;
    private string? deleted, chosen;

    public MinutesView()
    {
        InitializeComponent();
        SizeChanged += (_, change) => { if (change.WidthChanged && client != null) Draw(); };
    }

    /// <summary>Raised with the item whose words the user wants to see. The sound moves there as well.</summary>
    internal event Action<MinuteItem>? Chosen;

    private static App App => (App)Application.Current;

    /// <summary>The order the user reads ready minutes in. During a call they are always by kinds.</summary>
    internal bool ByFlow => !client.Busy && !App.Options.MinutesByKind;

    internal bool Editing => Editor.IsOpen;
    internal bool HighlightNew { get; set; }

    internal void Use(CallClient value, Action<Func<Task>> command, Listening sound) =>
        (client, run, listening) = (value, command, sound);

    internal void CloseEditor() => Editor.IsOpen = false;

    /// <summary>Another call is shown.</summary>
    internal void Reset()
    {
        (drawn, deleted, chosen) = (null, null, null);
        CloseEditor();
        Deleted.Visibility = Visibility.Collapsed;
        Scroll.ScrollToTop();
    }

    internal void Draw()
    {
        var live = client.Busy;
        var state = (client.MinuteItems, live, ActualWidth >= Columns, client.Minutes?.State, App.Options.MinutesByKind);
        if (drawn == state) return;
        var previous = drawn?.Items.Select(item => item.Id).ToHashSet();
        drawn = state;
        // The list is small, so it is made again. The keyboard must stay where it was.
        var focused = IsKeyboardFocusWithin ? (Keyboard.FocusedElement as FrameworkElement)?.Tag as string : null;
        Items.Children.Clear();
        Empty.Visibility = client.MinuteItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyTitle.Text, EmptyText.Text) = client.Minutes switch
        {
            { State: "later" } => (Speech.Of("Протокол будет после звонка", "The minutes come after the call"), Speech.Of("Модель прочитает весь разговор сразу, когда запись закончится.", "The model will read the whole conversation at once when the recording ends.")),
            { On: true } when live => (Speech.Of("Пунктов пока нет", "No items yet"), Speech.Of("Первые появятся через пару минут разговора: вопросы, поручения и решения.", "The first ones will appear after a couple of minutes: questions, tasks and decisions.")),
            { State: "finishing" or "updating" or "waiting" } => (Speech.Of("Собираем протокол", "Writing the minutes"), Speech.Of("Модель читает разговор. Остановить можно внизу окна.", "The model is reading the conversation. You can stop it at the bottom of the window.")),
            { State: "done" } => (Speech.Of("Пунктов нет", "No items"), Speech.Of("Вопросов, поручений и решений в разговоре не нашлось.", "There were no questions, tasks or decisions in the conversation.")),
            { On: true } => (Speech.Of("Пунктов пока нет", "No items yet"), Speech.Of("Протокол остановился. Почему, написано внизу окна.", "The minutes have stopped. The reason is at the bottom of the window.")),
            _ when live => (Speech.Of("Протокол не ведётся", "No minutes are being written"), Speech.Of("Его можно включить в любой момент, внизу окна.", "You can turn them on at any moment, at the bottom of the window.")),
            _ => (Speech.Of("Протокола нет", "There are no minutes"), Speech.Of("Его можно собрать и сейчас: нажмите внизу на «Протокол» и выберите, кто его составит.", "You can still write them: press “Minutes” at the bottom and choose who writes them.")),
        };
        var collecting = !live && client.MinuteItems.Count == 0 && client.Minutes?.State is "finishing" or "updating" or "waiting";
        WorkingSign.Visibility = collecting ? Visibility.Visible : Visibility.Collapsed;
        WorkingSign.State = new RaySignState { Count = 48, Working = collecting };
        var flow = live ? [] : MinutesText.Flow(client.MinuteItems);
        drawing = true;
        Order.Visibility = flow.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        (FlowChoice.IsChecked, KindChoice.IsChecked) = (ByFlow, !ByFlow);
        drawing = false;
        if (flow.Count > 0 && ByFlow) DrawFlow(flow, previous);
        else DrawKinds(live, previous);
        if (focused != null)
            Items.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())
                .FirstOrDefault(button => button.Tag as string == focused)?.Focus();
    }

    private void OrderChosen(object sender, RoutedEventArgs e)
    {
        if (drawing || client == null) return;
        App.SaveOptions(App.Options with { MinutesByKind = KindChoice.IsChecked == true });
        Draw();
        Scroll.ScrollToTop();
    }

    private void DrawFlow(IReadOnlyList<(MinuteItem? Topic, IReadOnlyList<MinuteItem> Items)> flow, HashSet<string>? previous)
    {
        foreach (var (topic, items) in flow)
        {
            if (topic != null)
            {
                var head = Row(topic, alone: false, flow: true);
                head.Margin = new Thickness(0, Items.Children.Count == 0 ? 0 : 20, 0, 4);
                Add(head, topic, previous);
            }
            foreach (var item in items) Add(Row(item, alone: false, flow: true), item, previous);
        }
        if (MinutesText.Tasks(client.MinuteItems) is not { Count: > 0 } tasks) return;
        var line = new Border { Height = 1, Margin = new Thickness(10, 24, 10, 18) };
        line.SetResourceReference(BackgroundProperty, "Line");
        Items.Children.Add(line);
        Items.Children.Add(new TextBlock { Text = Speech.Of("Кто что делает", "Who does what"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 4) }.Sized("SectionSize"));
        foreach (var item in tasks) Items.Children.Add(Row(item, alone: false));
    }

    private void Add(DockPanel row, MinuteItem item, HashSet<string>? previous)
    {
        Items.Children.Add(row);
        if (!HighlightNew || previous == null || previous.Contains(item.Id) || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var color = ((SolidColorBrush)FindResource("Tint")).Color;
        var brush = new SolidColorBrush(color);
        row.Background = brush;
        brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(color, Color.FromArgb(0, color.R, color.G, color.B), TimeSpan.FromSeconds(MotionTimings.Seconds("protocol-new"))));
    }

    private void DrawKinds(bool live, HashSet<string>? previous)
    {
        foreach (var (title, items) in MinutesText.Sections(client.MinuteItems, live))
        {
            var head = new TextBlock { Text = title, Margin = new Thickness(10, Items.Children.Count == 0 ? 0 : 22, 0, 4) };
            if (items[0].Kind != "topic") head.Sized("SectionSize").FontWeight = FontWeights.SemiBold;
            else
            {
                // Here the topic itself is the heading.
                head.Sized("NoteSize").Margin = new Thickness(10, 0, 0, 0);
                head.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            }
            Items.Children.Add(head);
            foreach (var item in items) Add(Row(item, alone: items.Count == 1), item, previous);
        }
    }

    private DockPanel Row(MinuteItem item, bool alone, bool flow = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var dots = new Path { Data = Geometry.Parse("M0,0 h0.01 M6,0 h0.01 M12,0 h0.01"), StrokeThickness = 3 };
        var more = Small(dots, item.Id + " edit", Speech.Of("Изменить или удалить", "Edit or delete"), Speech.Of($"Изменить: {item.Text}", $"Edit: {item.Text}"));
        more.Click += (_, _) => Edit(item, more);
        row.Children.Add(more);

        var text = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        if (item.Open || item.Kind == "topic") text.FontWeight = FontWeights.SemiBold;
        if (item.Kind == "topic" && alone) text.Sized("PageSize").LineHeight = 27;
        if (flow && item.Kind == "topic") text.Sized("SectionSize").LineHeight = 24;
        if (item.Cancelled != null)
        {
            text.TextDecorations = TextDecorations.Strikethrough;
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }
        var jump = new Button
        {
            Content = flow && item.Kind != "topic" ? Step(item, text) : item.Kind == "action" && drawn!.Value.Roomy ? Line(item, text) : Block(item, text),
            Tag = item.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 10, 7),
            ToolTip = Speech.Of("Показать в разговоре", "Show in the conversation"),
        };
        if (item.Id == chosen) jump.SetResourceReference(BackgroundProperty, "Tint");
        AutomationProperties.SetName(jump, item.Text + (item.Open ? Speech.Of(", ответа пока нет", ", no answer yet") : ""));
        jump.Click += (_, _) => Choose(item);
        row.Children.Add(jump);
        return row;
    }

    private void Choose(MinuteItem item)
    {
        (chosen, drawn) = (item.Id, null);
        Draw();
        Chosen?.Invoke(item);
    }

    private Button Small(Path icon, string tag, string hint, string name)
    {
        icon.Style = (Style)FindResource("Icon");
        icon.SetResourceReference(Shape.StrokeProperty, "Muted");
        var button = new Button
        {
            Content = icon, Tag = tag, ToolTip = hint, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(9, 0, 9, 0),
        };
        AutomationProperties.SetName(button, name);
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }

    /// <summary>What, who and when in three columns.</summary>
    private static Grid Line(MinuteItem item, TextBlock text)
    {
        var line = new Grid();
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(134), new GridLength(112) })
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var who = new TextBlock { Text = item.Owner?.Label ?? Speech.Of("Не назначен", "Nobody yet") };
        if (item.Owner != null) who.FontWeight = FontWeights.SemiBold;
        who.SetResourceReference(TextBlock.ForegroundProperty, SpeakerBrush.Key(item.Owner?.Speaker));
        var due = new TextBlock { Text = item.Cancelled != null ? Speech.Of("отменено", "cancelled") : item.Due ?? Speech.Of("без срока", "no due date") };
        due.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        line.Children.Add(text);
        foreach (var (cell, column) in new[] { (who, 1), (due, 2) })
        {
            (cell.Sized("NoteSize").TextWrapping, cell.Margin) = (TextWrapping.Wrap, new Thickness(14, 2, 0, 0));
            Grid.SetColumn(cell, column);
            line.Children.Add(cell);
        }
        return line;
    }

    private DockPanel Block(MinuteItem item, TextBlock text)
    {
        var words = new StackPanel();
        words.Children.Add(text);
        if (item.Answer != null)
            words.Children.Add(new TextBlock { Text = "— " + item.Answer.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
        if (item.Summary != null) words.Children.Add(new TextBlock { Text = item.Summary, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
        if (item.Kind != "topic" || item.Summary == null) words.Children.Add(Note(item));
        var content = new DockPanel();
        if (item.Kind is "question" or "decision")
        {
            // An empty circle is a question still waiting for its answer.
            var mark = new Ellipse
            {
                Width = 10, Height = 10, StrokeThickness = 2, Margin = new Thickness(0, 6, 12, 0), VerticalAlignment = VerticalAlignment.Top,
            };
            var color = item.Open ? "Accent" : "Muted";
            mark.SetResourceReference(Shape.StrokeProperty, color);
            if (!item.Open && item.Cancelled == null) mark.SetResourceReference(Shape.FillProperty, color);
            content.Children.Add(mark);
        }
        content.Children.Add(words);
        return content;
    }

    /// <summary>One item in the order of the conversation: a mark, the word for its kind, the text and the time.</summary>
    private DockPanel Step(MinuteItem item, TextBlock text)
    {
        var content = new DockPanel();
        var mark = new Path
        {
            Data = Geometry.Parse(item.Kind switch
            {
                "question" => "M4.5,5 A3,3 0 1 1 9,7.6 C8,8.2 7.5,8.7 7.5,9.8 M7.5,13 v0.01",
                "decision" => "M2.5,8 L6,11.5 L13,4",
                "action" => "M2.5,7.5 H12.5 M8.5,3.5 L12.5,7.5 L8.5,11.5",
                _ => "M5,7.5 H10",
            }),
            Width = 15, Height = 15, Margin = new Thickness(0, 3, 11, 0), VerticalAlignment = VerticalAlignment.Top,
            Style = (Style)FindResource("Icon"), Stretch = Stretch.None,
        };
        mark.SetResourceReference(Shape.StrokeProperty, item.Cancelled == null && (item.Kind is "decision" or "action" || item.Open) ? "Accent" : "Muted");
        content.Children.Add(mark);
        if (client.FindRow(item.Utterance, item.Offset) is { } said)
        {
            var time = new TextBlock { Text = CallTime.Format(said.Part.Start), Margin = new Thickness(12, 2, 0, 0) }.Sized("NoteSize");
            time.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(time, Dock.Right);
            content.Children.Add(time);
        }
        text.FontWeight = FontWeights.Normal;
        if (MinutesText.Kind(item) is { Length: > 0 } kind)
        {
            text.Text = "";
            text.Inlines.Add(new Run(kind + ": ") { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new Run(item.Text));
        }
        var words = new StackPanel();
        words.Children.Add(text);
        var under = new TextBlock { LineHeight = 18, TextWrapping = TextWrapping.Wrap }.Sized("NoteSize");
        under.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        if (item.Kind == "question") under.Inlines.Add(new Run(item.Answer?.Text ?? Speech.Of("Ответа пока нет", "No answer yet")));
        if (item.Kind == "action")
        {
            var who = new Run(item.Owner?.Label ?? Speech.Of("Никто не назначен", "Nobody is assigned"));
            if (item.Owner != null)
            {
                who.FontWeight = FontWeights.SemiBold;
                who.SetResourceReference(TextElement.ForegroundProperty, SpeakerBrush.Key(item.Owner.Speaker));
            }
            under.Inlines.Add(who);
            under.Inlines.Add(new Run(Speech.Of($", {(item.Due == null ? "без срока" : $"срок: {item.Due}")}", $", {(item.Due == null ? "no due date" : $"due: {item.Due}")}")));
        }
        if (item.Cancelled != null) under.Inlines.Add(new Run(under.Inlines.Count > 0 ? Speech.Of(", отменено", ", cancelled") : Speech.Of("Отменили позже в разговоре", "Cancelled later in the conversation")));
        if (under.Inlines.Count > 0) words.Children.Add(under);
        content.Children.Add(words);
        return content;
    }

    /// <summary>Who and when, in small letters.</summary>
    private TextBlock Note(MinuteItem item)
    {
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) }.Sized("NoteSize");
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        // Who does it matters more than who has said it.
        var action = item.Kind == "action";
        var (speaker, name) = action ? (item.Owner?.Speaker, item.Owner?.Label) : (item.Speaker, item.Label);
        if (name != null)
        {
            var who = new Run(name) { FontWeight = FontWeights.SemiBold };
            if (speaker != null) who.SetResourceReference(TextElement.ForegroundProperty, SpeakerBrush.Key(speaker));
            note.Inlines.Add(who);
        }
        else if (action) note.Inlines.Add(new Run(Speech.Of("Никто не назначен", "Nobody is assigned")));
        var rest = new List<string>();
        if (item.Due != null) rest.Add(Speech.Of($"срок: {item.Due}", $"due: {item.Due}"));
        if (client.FindRow(item.Utterance, item.Offset) is { } row) rest.Add(CallTime.Format(row.Part.Start));
        if (item.Cancelled != null) rest.Add(Speech.Of("отменено", "cancelled"));
        foreach (var part in rest) note.Inlines.Add(new Run((note.Inlines.Count > 0 ? ", " : "") + part));
        return note;
    }

    // Editing

    private void Edit(MinuteItem item, Button from)
    {
        Fields.Children.Clear();
        var text = Field(Speech.Of("Текст", "Text"), item.Text, 500);
        var answer = item.Kind == "question" ? Field(Speech.Of("Ответ", "Answer"), item.Answer?.Text ?? "", 500) : null;
        ComboBox? owner = null;
        TextBox? due = null;
        if (item.Kind == "action")
        {
            owner = new ComboBox();
            FillPeople(owner, item.Owner);
            Label(Speech.Of("Кто делает", "Who does it"), owner);
            due = Field(Speech.Of("Срок", "Due"), item.Due ?? "", 100);
        }
        var before = owner?.SelectedItem;
        var save = new Button { Content = Speech.Of("Сохранить", "Save"), Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 14, 0, 0) };
        text.TextChanged += (_, _) => save.IsEnabled = text.Text.Trim() != "";
        save.Click += (_, _) =>
        {
            var fields = new Dictionary<string, object?>();
            Compare(fields, "text", text, item.Text);
            Compare(fields, "answer", answer, item.Answer?.Text);
            Compare(fields, "due", due, item.Due);
            if (owner?.SelectedItem is Person person && !ReferenceEquals(person, before))
                fields["owner"] = person.Value == null ? null : new Dictionary<string, object> { ["speaker"] = person.Value };
            Send(item, fields);
        };
        Fields.Children.Add(save);
        var actions = new WrapPanel { Margin = new Thickness(-10, 4, 0, 0) };
        if (item.Kind is "decision" or "action")
            actions.Children.Add(Quiet(item.Cancelled == null ? Speech.Of("Пометить отменённым", "Mark as cancelled") : Speech.Of("Снова действует", "Valid again"),
                () => Send(item, new() { ["cancelled"] = item.Cancelled == null })));
        actions.Children.Add(Quiet(Speech.Of("Удалить", "Delete"), () => Delete(item)));
        Fields.Children.Add(actions);
        // The list may be drawn again while this is open, so it is tied to a place and not to the button.
        Editor.PlacementTarget = this;
        Editor.PlacementRectangle = new Rect(from.TranslatePoint(default, this), from.RenderSize);
        Editor.IsOpen = true;
        Dispatcher.BeginInvoke(() => { text.Focus(); text.SelectAll(); }, DispatcherPriority.Input);
    }

    private void FillPeople(ComboBox box, MinuteOwner? owner)
    {
        // The core finds people by what they have said, so only those who spoke are offered.
        var people = new List<Person> { new(null, Speech.Of("Никто не назначен", "Nobody is assigned")) };
        if (client.Feed.Any(row => row.Mine)) people.Add(new("me", Speech.Of("Я", "Me")));
        people.AddRange(client.Speakers.Where(speaker => speaker.Count > 0).Select(speaker => new Person(speaker.Id, speaker.Name)));
        var now = owner == null ? 0 : people.FindIndex(person => person.Name == owner.Label);
        if (now < 0)
        {
            people.Insert(0, new Person("", owner!.Label)); // A name that was only heard. It is sent nowhere.
            now = 0;
        }
        box.ItemsSource = people;
        box.SelectedIndex = now;
    }

    private static void Compare(Dictionary<string, object?> fields, string name, TextBox? box, string? old)
    {
        if (box == null) return;
        var value = box.Text.Trim();
        if (value != (old ?? "")) fields[name] = value == "" ? null : value;
    }

    private void Send(MinuteItem item, Dictionary<string, object?> fields)
    {
        Editor.IsOpen = false;
        if (fields.Count > 0) run(() => client.EditMinutesAsync(item.Id, fields));
    }

    private void Delete(MinuteItem item)
    {
        Editor.IsOpen = false;
        run(async () =>
        {
            await client.EditMinutesAsync(item.Id, new Dictionary<string, object?> { ["deleted"] = true });
            deleted = item.Id;
            Deleted.Visibility = Visibility.Visible;
        });
    }

    private void Restore(object sender, RoutedEventArgs e) => run(async () =>
    {
        if (deleted is { } item) await client.EditMinutesAsync(item, new Dictionary<string, object?> { ["deleted"] = false });
        deleted = null;
        Deleted.Visibility = Visibility.Collapsed;
    });

    private TextBox Field(string name, string value, int limit)
    {
        var box = new TextBox { Text = value, MaxLength = limit, MaxHeight = 110, Style = (Style)FindResource("Field") };
        Label(name, box);
        return box;
    }

    private void Label(string name, Control control)
    {
        var label = new TextBlock { Text = name, Margin = new Thickness(0, Fields.Children.Count == 0 ? 0 : 10, 0, 4) }.Sized("NoteSize");
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(control, name);
        Fields.Children.Add(label);
        Fields.Children.Add(control);
    }

    private Button Quiet(string text, Action action)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("Quiet") };
        button.Click += (_, _) => action();
        return button;
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Editor.IsOpen = false;
    }
}
