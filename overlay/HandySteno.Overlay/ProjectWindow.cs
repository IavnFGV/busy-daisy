using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HandySteno.Client;

namespace HandySteno.Overlay;

public partial class MinutesWindow
{
    private string? sheetProject;
    private SavedCall? OwnerProject => client.Project
        ? client.Calls?.FirstOrDefault(c => c.Id == client.Id)
        : client.Calls?.FirstOrDefault(c => c.Items?.Any(item => item.Id == client.Id) == true);

    private void ProjectMenu(object sender, RoutedEventArgs e)
    {
        if (OwnerProject is not { } project) return;
        var menu = new ContextMenu { PlacementTarget = ProjectButton };
        ThemeMenu(menu);
        void Add(string name, Action click)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Add("Весь проект", () => Run(async () => { listening.Stop(); await client.OpenProjectAsync(project.Id); }));
        foreach (var call in project.Items ?? [])
            Add($"{call.Index + 1}. {Shelf.Title(call)}", () => CallsPage.Open(call.Id));
        menu.Items.Add(new Separator());
        Add("Порядок и состав…", () => { sheetProject = project.Id; DrawProjectSheet(); ProjectSheet.Visibility = Visibility.Visible; });
        menu.IsOpen = true;
    }

    internal void ShowProjectOrder()
    {
        sheetProject = client.Id;
        DrawProjectSheet();
        ProjectSheet.Visibility = Visibility.Visible;
    }
    internal void CloseProjectOrder() => CloseProjectSheet(this, new());

    private void DrawProjectSheet(string? focus = null)
    {
        if (sheetProject == null) return;
        var project = client.Calls?.FirstOrDefault(c => c.Id == sheetProject);
        if (project == null) { CloseProjectSheet(this, new()); return; }
        ProjectRows.Children.Clear();
        var items = project.Items ?? [];
        foreach (var call in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = true };
            void Button(string text, bool enabled, Func<Task> command)
            {
                var button = new Button { Content = text, IsEnabled = enabled };
                button.Click += (_, _) => Run(async () => { await command(); DrawProjectSheet(call.Id); });
                DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
            }
            Button("Убрать", true, () => client.RemoveFromProjectAsync(project.Id, call.Id));
            Button("↓", call.Index < items.Count - 1, () => client.MoveInProjectAsync(project.Id, call.Id, call.Index + 1));
            Button("↑", call.Index > 0, () => client.MoveInProjectAsync(project.Id, call.Id, call.Index - 1));
            var label = $"{call.Index + 1}. {Shelf.Title(call)} · {Shelf.Length(call.LengthS)}";
            var name = new Button { Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = label, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(name, label);
            row.KeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Up or Key.Down)) return;
                var index = call.Index + (e.SystemKey == Key.Up ? -1 : 1);
                if (index >= 0 && index < items.Count) Run(async () => { await client.MoveInProjectAsync(project.Id, call.Id, index); DrawProjectSheet(call.Id); });
                e.Handled = true;
            };
            row.Children.Add(name); ProjectRows.Children.Add(row);
            if (call.Id == focus || focus == null && call == items.FirstOrDefault()) Dispatcher.BeginInvoke(() => name.Focus());
        }
    }

    private void CloseProjectSheet(object sender, RoutedEventArgs e)
    {
        ProjectSheet.Visibility = Visibility.Collapsed;
        sheetProject = null;
        ProjectButton.Focus();
    }

    private void ProjectSheetKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseProjectSheet(sender, e); e.Handled = true;
    }

    private void AddProjectRecording(object sender, RoutedEventArgs e)
    {
        var id = sheetProject;
        if (id == null) return;
        var menu = new ContextMenu();
        ThemeMenu(menu);
        foreach (var call in client.Calls?.Where(c => c.Sort != Kinds.Project) ?? [])
        {
            var item = new MenuItem { Header = Shelf.Title(call) };
            item.Click += (_, _) => Run(async () => { await client.AddToProjectAsync(id, [call.Id]); DrawProjectSheet(call.Id); });
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Нет свободных записей. Сначала откройте файл.", IsEnabled = false });
        menu.IsOpen = true;
    }

    internal static void ThemeMenu(ContextMenu menu)
    {
        menu.SetResourceReference(Control.BackgroundProperty, "Raised");
        menu.SetResourceReference(Control.ForegroundProperty, "Ink");
        menu.SetResourceReference(Control.BorderBrushProperty, "Line");
    }

    private void DissolveProject(object sender, RoutedEventArgs e)
    {
        if (sheetProject is not { } id) return;
        Run(async () => { listening.Stop(); await client.DissolveProjectAsync(id); CloseProjectSheet(sender, e); });
    }
}
