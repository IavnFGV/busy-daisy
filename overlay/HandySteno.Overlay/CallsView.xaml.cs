using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Calls in the folder: open one or throw it away.</summary>
public partial class CallsView : UserControl
{
    private CallClient client = null!;
    private CallPlayer player = null!;
    private Action<Func<Task>> run = null!;
    private (IReadOnlyList<SavedCall>? Calls, bool Busy, string? Shown, string? Asked)? drawn;
    private string? asked;

    public CallsView() => InitializeComponent();

    /// <summary>The chosen call is shown now.</summary>
    internal event Action? Opened;

    internal void Use(CallClient value, Action<Func<Task>> command, CallPlayer sound) => (client, run, player) = (value, command, sound);

    internal void Begin()
    {
        asked = null;
        run(client.ListCallsAsync);
    }

    internal void Draw()
    {
        var state = (client.Calls, client.Busy, client.Id, asked);
        if (drawn == state) return;
        drawn = state;
        Note.Text = client.Calls switch
        {
            null => "Читаем папку…",
            { Count: 0 } => "В папке записей пока пусто.",
            _ when client.Busy => "Идёт запись. Открыть прошлый звонок можно будет после неё.",
            _ => "",
        };
        Note.Visibility = Note.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        Rows.Children.Clear();
        foreach (var call in client.Calls ?? []) Rows.Children.Add(call.Id == asked ? Question(call) : Row(call));
    }

    private DockPanel Row(SavedCall call)
    {
        var title = CallsText.Title(call.Started, DateTime.Now);
        var delete = new Button
        {
            Content = "Удалить", Style = (Style)FindResource("Quiet"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 4, 0, 0),
        };
        AutomationProperties.SetName(delete, $"Удалить: {title}");
        delete.Click += (_, _) => Ask(call.Id);
        DockPanel.SetDock(delete, Dock.Right);

        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        if ((call.Topic ?? call.Words) is { } about)
            words.Children.Add(new TextBlock { Text = about, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        var facts = new TextBlock
        {
            Text = CallsText.Facts(call, call.Id == client.Id), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        };
        facts.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        words.Children.Add(facts);
        var open = new Button
        {
            Content = words, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8, 10, 8), IsEnabled = !client.Busy,
        };
        if (call.Id == client.Id) open.SetResourceReference(BackgroundProperty, "Tint");
        AutomationProperties.SetName(open, $"{title}. {facts.Text}");
        open.Click += (_, _) => run(async () =>
        {
            player.Stop();
            await client.OpenCallAsync(call.Id);
            Opened?.Invoke();
        });
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(delete);
        row.Children.Add(open);
        return row;
    }

    private Border Question(SavedCall call)
    {
        var words = new StackPanel();
        words.Children.Add(new TextBlock
        {
            Text = $"Удалить звонок целиком? {CallsText.Title(call.Started, DateTime.Now)}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        words.Children.Add(new TextBlock
        {
            Text = "Звук, текст и протокол уйдут в корзину Windows. Пока она не очищена, их можно вернуть.", TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 8),
        });
        var delete = new Button { Content = "Удалить", Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 0, 14, 0) };
        delete.Click += (_, _) => run(async () =>
        {
            asked = null;
            player.Stop(); // Open files cannot be thrown away.
            try { await client.DeleteCallAsync(call.Id); }
            finally { await client.ListCallsAsync(); }
        });
        var keep = new Button { Content = "Оставить", Margin = new Thickness(6, 0, 0, 0) };
        keep.Click += (_, _) => Ask(null);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(delete);
        actions.Children.Add(keep);
        words.Children.Add(actions);
        Dispatcher.BeginInvoke(() => keep.Focus(), DispatcherPriority.Input);
        var frame = new Border { Child = words, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 4) };
        frame.SetResourceReference(Border.BackgroundProperty, "WarningTint");
        return frame;
    }

    private void Ask(string? call)
    {
        asked = call;
        Draw();
    }
}
