using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HandySteno.Overlay;

public partial class MinutesWindow
{
    private bool protocolPane;
    private bool NarrowReading => PlayerPlan.NarrowReading(ActualWidth);
    private bool HasProtocol => !client.Project && (client.MinuteItems.Count > 0 || client.Busy && client.Minutes?.On == true
        || client.Minutes?.State is "finishing" or "updating" or "waiting");

    private void DrawReadingLayout()
    {
        if (Talk == null) return;
        var detached = ProtocolDetached;
        if (!HasProtocol) protocolPane = false;
        var single = NarrowReading || !HasProtocol || detached;
        Show(ProtocolNotice, detached);
        Show(OpenProtocolButton, client.Past && HasProtocol && !detached && !returningProtocol);
        Show(PaneTabs, CallPage.Visibility == Visibility.Visible && NarrowReading && HasProtocol && !detached);
        Show(NarrowCopyProtocol, !detached && protocolPane && client.MinuteItems.Count > 0);
        Show(ProtocolHost, !detached && (!single || protocolPane && NarrowReading));
        Show(Talk, detached || (single ? !protocolPane || !NarrowReading : talk));
        Grid.SetColumn(Talk, single ? 0 : 1);
        Grid.SetColumnSpan(Talk, single ? 2 : 1);
        Grid.SetColumnSpan(ProtocolHost, single ? 2 : 1);
        Talk.BorderThickness = single ? new Thickness(0) : new Thickness(1, 0, 0, 0);
        TalkColumn.Width = new GridLength(!single && talk ? 1 : 0, GridUnitType.Star);
        Show(TalkButton, CallPage.Visibility == Visibility.Visible && !single);
        Show(CopyButton, CallPage.Visibility == Visibility.Visible && !NarrowReading && client.MinuteItems.Count > 0);
        Show(MarkButton, CallPage.Visibility == Visibility.Visible && !NarrowReading && client.Past && client.File != null && client.Kind != HandySteno.Client.Kinds.Call);
        Show(WhenText, !calls && !NarrowReading);
        ConversationTab.FontWeight = protocolPane ? FontWeights.Normal : FontWeights.SemiBold;
        ProtocolTab.FontWeight = protocolPane ? FontWeights.SemiBold : FontWeights.Normal;
        ConversationTab.SetResourceReference(Control.BackgroundProperty, protocolPane ? "Surface" : "Tint");
        ProtocolTab.SetResourceReference(Control.BackgroundProperty, protocolPane ? "Tint" : "Surface");
    }

    private void ChooseConversation(object sender, RoutedEventArgs e) { protocolPane = false; DrawReadingLayout(); }
    private void ChooseProtocol(object sender, RoutedEventArgs e) { HideSearch(); protocolPane = true; DrawReadingLayout(); }

    internal void FindConversation(string query)
    {
        OpenSearch();
        SearchBox.Text = query;
    }

    private void OpenSearch()
    {
        protocolPane = false;
        talk = true;
        DrawReadingLayout();
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void HideSearch()
    {
        SearchBar.Visibility = Visibility.Collapsed;
        SearchBox.Clear();
        Feed.Search("");
    }

    private void CloseSearch(object sender, RoutedEventArgs e) { HideSearch(); ConversationTab.Focus(); if (!ConversationTab.IsVisible) CopyTalkButton.Focus(); }
    private void NextMatch(object sender, RoutedEventArgs e) => Feed.NextSearch(1);
    private void PreviousMatch(object sender, RoutedEventArgs e) => Feed.NextSearch(-1);
    private void SearchTextChanged(object sender, TextChangedEventArgs e) => Feed.Search(SearchBox.Text);

    private bool SearchShortcut(KeyEventArgs e)
    {
        if (!CallPage.IsVisible || MinutesList.Editing || Feed.MenuOpen || CopyChoices.IsOpen || Strip.MenuOpen) return false;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { OpenSearch(); return true; }
        if (SearchBar.Visibility != Visibility.Visible) return false;
        if (e.Key == Key.Escape) { CloseSearch(this, new()); return true; }
        if (SearchBox.IsKeyboardFocusWithin && e.Key == Key.Enter && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift) Feed.NextSearch(-1);
            else Feed.JumpToSearch();
            return true;
        }
        return false;
    }
}
