using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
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

    private CallClient client = null!;
    private Action<Func<Task>> run = null!;
    private IReadOnlyList<MinuteItem>? drawn;
    private bool drawnLive;
    private string? deleted;

    public MinutesView() => InitializeComponent();

    /// <summary>Raised with the item whose words the user wants to see.</summary>
    internal event Action<MinuteItem>? Chosen;

    internal bool Editing => Editor.IsOpen;

    internal void Use(CallClient value, Action<Func<Task>> command) => (client, run) = (value, command);

    internal void CloseEditor() => Editor.IsOpen = false;

    /// <summary>Another call begins.</summary>
    internal void Reset()
    {
        (drawn, deleted) = (null, null);
        Deleted.Visibility = Visibility.Collapsed;
        Scroll.ScrollToTop();
    }

    internal void Draw()
    {
        var live = client.Busy;
        if (ReferenceEquals(drawn, client.MinuteItems) && drawnLive == live) return;
        (drawn, drawnLive) = (client.MinuteItems, live);
        // The list is small, so it is made again. The keyboard must stay where it was.
        var focused = IsKeyboardFocusWithin ? (Keyboard.FocusedElement as FrameworkElement)?.Tag as string : null;
        Items.Children.Clear();
        EmptyText.Visibility = drawn.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = live ? "Здесь появятся темы, вопросы, решения и поручения." : "Пунктов нет.";
        foreach (var (title, items) in MinutesText.Sections(drawn, live))
        {
            Items.Children.Add(new TextBlock
            {
                Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, Items.Children.Count == 0 ? 0 : 14, 0, 4),
            });
            foreach (var item in items) Items.Children.Add(Row(item));
        }
        if (focused != null)
            Items.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())
                .FirstOrDefault(button => button.Tag as string == focused)?.Focus();
    }

    private DockPanel Row(MinuteItem item)
    {
        var dots = new Path { Data = Geometry.Parse("M0,0 h0.01 M6,0 h0.01 M12,0 h0.01"), Style = (Style)FindResource("Icon"), StrokeThickness = 3 };
        dots.SetResourceReference(Shape.StrokeProperty, "Muted");
        var more = new Button
        {
            Content = dots, Tag = item.Id + " edit", VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 0, 8, 0),
            ToolTip = "Изменить или удалить",
        };
        AutomationProperties.SetName(more, $"Изменить: {item.Text}");
        more.Click += (_, _) => Edit(item, more);
        DockPanel.SetDock(more, Dock.Right);

        var text = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        if (item.Open) text.FontWeight = FontWeights.SemiBold;
        if (item.Cancelled != null)
        {
            text.TextDecorations = TextDecorations.Strikethrough;
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }
        var words = new StackPanel();
        words.Children.Add(text);
        if (item.Answer != null)
            words.Children.Add(new TextBlock { Text = "— " + item.Answer.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
        words.Children.Add(Note(item));

        var content = new DockPanel();
        if (item.Kind != "topic")
        {
            // An empty circle is a question still waiting for its answer.
            var mark = new Ellipse
            {
                Width = 10, Height = 10, StrokeThickness = 2, Margin = new Thickness(0, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top,
            };
            var color = item.Open ? "Accent" : "Muted";
            mark.SetResourceReference(Shape.StrokeProperty, color);
            if (!item.Open && item.Cancelled == null) mark.SetResourceReference(Shape.FillProperty, color);
            content.Children.Add(mark);
        }
        content.Children.Add(words);
        var jump = new Button
        {
            Content = content, Tag = item.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6),
            ToolTip = "Показать в разговоре",
        };
        AutomationProperties.SetName(jump, item.Text + (item.Open ? ", ответа пока нет" : ""));
        jump.Click += (_, _) => Chosen?.Invoke(item);
        var row = new DockPanel { Margin = new Thickness(-8, 0, 0, 2) };
        row.Children.Add(more);
        row.Children.Add(jump);
        return row;
    }

    /// <summary>Who and when, in small letters.</summary>
    private TextBlock Note(MinuteItem item)
    {
        var note = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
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
        else if (action) note.Inlines.Add(new Run("Никто не назначен"));
        var rest = new List<string>();
        if (item.Due != null) rest.Add($"срок: {item.Due}");
        if (client.FindRow(item.Utterance, item.Offset) is { } row) rest.Add(CallTime.Format(row.Part.Start));
        if (item.Open) rest.Add("ответа пока нет");
        if (item.Cancelled != null) rest.Add("отменено");
        foreach (var part in rest) note.Inlines.Add(new Run((note.Inlines.Count > 0 ? ", " : "") + part));
        return note;
    }

    // Editing

    private void Edit(MinuteItem item, Button from)
    {
        Fields.Children.Clear();
        var text = Field("Текст", item.Text, 500);
        var answer = item.Kind == "question" ? Field("Ответ", item.Answer?.Text ?? "", 500) : null;
        ComboBox? owner = null;
        TextBox? due = null;
        if (item.Kind == "action")
        {
            owner = new ComboBox();
            FillPeople(owner, item.Owner);
            Label("Кто делает", owner);
            due = Field("Срок", item.Due ?? "", 100);
        }
        var before = owner?.SelectedItem;
        var save = new Button { Content = "Сохранить", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 14, 0, 0) };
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
            actions.Children.Add(Quiet(item.Cancelled == null ? "Пометить отменённым" : "Снова действует",
                () => Send(item, new() { ["cancelled"] = item.Cancelled == null })));
        actions.Children.Add(Quiet("Удалить", () => Delete(item)));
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
        var people = new List<Person> { new(null, "Никто не назначен") };
        if (client.Feed.Any(row => row.Mine)) people.Add(new("me", "Я"));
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
        var label = new TextBlock { Text = name, FontSize = 13, Margin = new Thickness(0, Fields.Children.Count == 0 ? 0 : 10, 0, 4) };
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
