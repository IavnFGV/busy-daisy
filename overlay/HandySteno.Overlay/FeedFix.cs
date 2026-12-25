using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>What the model wrote where a person has corrected the text.</summary>
public sealed class HeardWords : IValueConverter
{
    public static string? Of(Part part) => part.Heard switch
    {
        null => null,
        "" => Speech.Text("feed.nothing-heard"),
        var words => Speech.Text("feed.heard", words),
    };

    public object? Convert(object value, Type type, object parameter, CultureInfo culture) => value is Part part ? Of(part) : null;
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Corrections of the words: a field beside the phrase. The core keeps what the model wrote.</summary>
public partial class FeedView
{
    private FeedRow? fixing;
    // Clicking past the field must not lose what has been typed.
    private (string? Call, int Utterance, int Offset, string Text)? unsaved;

    internal bool CanFix => !client.ReadOnly && !client.Busy && !client.Project && client.File is null or { State: "done" };

    private void FixByMouse(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || !CanFix || e.OriginalSource is DependencyObject source && Within<ButtonBase>(source, (DependencyObject)sender)) return;
        e.Handled = true;
        var row = (FeedRow)((FrameworkElement)sender).DataContext;
        // After this click, or its end would close the field at once.
        Dispatcher.BeginInvoke(() => OpenFix(row), DispatcherPriority.Input);
    }

    private static bool Within<T>(DependencyObject? child, DependencyObject root) where T : DependencyObject
    {
        for (; child != null && child != root; child = LogicalTreeHelper.GetParent(child) ?? (child is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(child) : null))
            if (child is T) return true;
        return false;
    }

    private void OpenRowMenu(object sender, ContextMenuEventArgs e)
    {
        var bubble = (Border)sender;
        if (bubble.DataContext is not FeedRow row) return;
        e.Handled = true;
        RowMenu(bubble, row, e.CursorLeft < 0).IsOpen = true;
    }

    internal ContextMenu RowMenu(FrameworkElement bubble, FeedRow row, bool keyboard)
    {
        var menu = ContextMenus.Create(bubble, keyboard);
        void Add(string text, Action act)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => Dispatcher.BeginInvoke(act);
            menu.Items.Add(item);
        }
        if (CanFix)
        {
            Add(Speech.Text("feed.correct-the-text"), () => OpenFix(row));
            if (row.Part.Heard != null) Add(Speech.Text("feed.as-it-was-heard"), () => run(() => client.FixAsync(row, null)));
        }
        Add(Speech.Text("feed.copy-the-phrase"), () =>
        {
            try { Clipboard.SetText(MinutesText.Words(row)); }
            catch (System.Runtime.InteropServices.ExternalException) { } // Another program holds the clipboard.
        });
        return menu;
    }

    internal void OpenFix(FeedRow row)
    {
        if (!CanFix || FeedList.ItemContainerGenerator.ContainerFromItem(row) is not ContentPresenter place || Bubble(place) is not { } bubble) return;
        CloseMenu();
        fixing = row;
        FixTitle.Text = Speech.Text("feed.correcting", row.Part.Label, CallTime.Format(row.Start));
        FixBox.Text = unsaved is { } draft && Same(draft, row) ? draft.Text : row.Part.Text;
        FixHeard.Text = HeardWords.Of(row.Part) ?? "";
        Show(FixHeard, row.Part.Heard != null);
        Show(FixReturn, row.Part.Heard != null);
        Show(FixListen, Playable);
        // Tied to a place and not to the bubble: rows are drawn again after every change.
        FixPopup.PlacementTarget = this;
        FixPopup.PlacementRectangle = new(bubble.TranslatePoint(default, this), bubble.RenderSize);
        FixPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => { FixBox.Focus(); FixBox.CaretIndex = FixBox.Text.Length; }, DispatcherPriority.Input);
    }

    private static bool Same((string? Call, int Utterance, int Offset, string Text) draft, FeedRow row) =>
        draft.Call == row.Call && draft.Utterance == row.Utterance && draft.Offset == row.Part.Offset;

    private void FixTyped(object sender, TextChangedEventArgs e) => FixSave.IsEnabled = !string.IsNullOrWhiteSpace(FixBox.Text);

    private void FixKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FixBox.Text = fixing?.Part.Text ?? "";
            CloseFix();
        }
        else if (e.Key == Key.Enter && FixBox.IsKeyboardFocused)
        {
            if (FixSave.IsEnabled) SaveFix(sender, e);
        }
        else return;
        e.Handled = true;
    }

    private void SaveFix(object sender, RoutedEventArgs e)
    {
        if (fixing is not { } row) return;
        var text = FixBox.Text;
        run(async () =>
        {
            // When saving fails, the field opens again with the same words.
            unsaved = (row.Call, row.Utterance, row.Part.Offset, text);
            await client.FixAsync(row, text);
            unsaved = null;
        });
        CloseFix(keep: true);
    }

    private void ReturnHeard(object sender, RoutedEventArgs e)
    {
        if (fixing is not { } row) return;
        CloseFix(keep: true);
        unsaved = null;
        run(() => client.FixAsync(row, null));
    }

    private void ListenToFix(object sender, RoutedEventArgs e)
    {
        if (fixing is not { } row) return;
        listening.Go(row.Start);
        if (!listening.Playing) listening.Play();
        FixBox.Focus();
    }

    private void CloseFix(bool keep = false)
    {
        if (keep) fixing = null;
        FixPopup.IsOpen = false;
        scroll?.Focus();
    }

    private void FixClosed(object? sender, EventArgs e)
    {
        if (fixing is not { } row) return;
        fixing = null;
        unsaved = FixBox.Text != row.Part.Text ? (row.Call, row.Utterance, row.Part.Offset, FixBox.Text) : null;
    }
}
