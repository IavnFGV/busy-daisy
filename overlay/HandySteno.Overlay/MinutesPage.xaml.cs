using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Connections of the minutes, how they are kept and what they may cost. A key goes to the core and is never shown again.</summary>
public partial class MinutesPage : UserControl
{
    private sealed record Row(string Id, string Name)
    {
        public override string ToString() => Name; // Shown by lists and read by screen readers.
    }

    private CallClient client = null!;
    private string provider = "gemini";
    private string? shown, keyFor;
    private bool replacing, saving, drawing;

    public MinutesPage()
    {
        InitializeComponent();
        NameChoices();
        this.FollowLanguage(() =>
        {
            drawing = true;
            NameChoices();
            Draw();
        });
    }

    private void NameChoices()
    {
        PaceBox.ItemsSource = MinutesText.Paces.Select(pace => new Row(pace.Seconds.ToString(), pace.Name)).ToList();
        DetailBox.ItemsSource = MinutesText.Details.Select(detail => new Row(detail.Id, detail.Name)).ToList();
    }

    internal void Use(CallClient value)
    {
        client = value;
        client.PropertyChanged += (_, _) => ((App)Application.Current).Guard(Draw);
        Draw();
    }

    private MinutesModel? Model => client.MinutesModels.FirstOrDefault(item => item.Id == provider);

    private void Draw()
    {
        drawing = true; // What the program selects itself is not a command.
        try
        {
            Offer(ProviderBox, client.MinutesModels.Select(item => new Row(item.Id, item.Name)).ToList(), provider);
            DrawConnection();
            DrawOptions();
            Show(ProblemText, ProblemText.Text != "");
            Show(LimitProblem, LimitProblem.Text != "");
        }
        finally { drawing = false; }
    }

    private void DrawConnection()
    {
        if (Model is not { } model) return;
        AboutText.Text = MinutesText.About(model);
        Show(OwnForm, model.Own);
        // The fields belong to the user. They are filled again only when another connection or a new address is shown.
        var now = $"{model.Id} {model.Address} {model.Model}";
        if (shown != now)
        {
            shown = now;
            if (model.Own) (AddressBox.Text, ModelBox.Text) = (model.Address, model.Model);
        }
        // A key belongs to the address it was typed for.
        if (keyFor != $"{model.Id} {model.Address}")
        {
            keyFor = $"{model.Id} {model.Address}";
            KeyBox.Clear();
            replacing = false;
        }
        OwnSave.IsEnabled = !saving && client.Connected && AddressBox.Text.Trim() != "" && ModelBox.Text.Trim() != "" && OwnChanged(model);
        // One main button on the screen: while a key is typed, it is the one that saves the key.
        OwnSave.SetResourceReference(StyleProperty, replacing ? "Quiet" : "Primary");
        OwnForget.IsEnabled = !saving && client.Connected;
        Show(OwnForget, model.Address != "");
        Show(ModelForm, model.Models is { Length: > 1 });
        // A name written into the file by hand is shown too.
        var names = (model.Models ?? []).Append(model.Model).Distinct();
        Offer(ModelsBox, names.Select(name => new Row(name, name)).ToList(), model.Model);

        var has = model.Key is "saved" or "memory";
        var asks = model.Key != null && model.Address != "";
        Show(KeyState, asks);
        KeyState.Text = MinutesText.Key(model);
        Show(KeyForm, asks && (replacing || model.Key == "none"));
        Show(KeyActions, asks && !replacing && model.Key != "none");
        ReplaceButton.Content = has ? Speech.Text("minutes.replace-the-key") : Speech.Text("minutes.add-a-key");
        Show(ForgetButton, has);
        Show(KeysButton, KeyPage(provider) != null);
        KeysButton.Content = Speech.Text("minutes.create-a-key", model.Name);
        Show(PaidBox, provider == "gemini");
        KeyWaitsText.Text = MinutesText.KeyWaits(model, AddressBox.Text);
        Show(KeyWaitsText, KeyWaitsText.Text != "");
        SaveButton.IsEnabled = !saving && KeyWaitsText.Text == "" && client.Connected && KeyBox.Password.Trim() != "" && (provider != "gemini" || PaidBox.IsChecked == true);

        // Unsaved fields are not what would be checked.
        CheckButton.ToolTip = model.Codex ? Speech.Text("minutes.a-short-request-without-the-text") : Speech.Text("minutes.a-short-request-without");
        CheckButton.IsEnabled = model.Ready && !saving && client.Connected && model.Check?.State != "checking" && !(model.Own && OwnChanged(model));
        CheckText.Text = MinutesText.Check(model.Check);
        Show(CheckText, CheckText.Text != "");
        CheckText.SetResourceReference(TextBlock.ForegroundProperty, model.Check?.State == "failed" ? "Warning" : "Muted");
    }

    private bool OwnChanged(MinutesModel model) => AddressBox.Text.Trim() != model.Address || ModelBox.Text.Trim() != model.Model;

    private void DrawOptions()
    {
        Show(OptionsPanel, client.MinutesOptions != null);
        if (client.MinutesOptions is not { } options) return;
        Offer(PaceBox, null, options.EveryS.ToString());
        Offer(DetailBox, null, options.Detail);
        MonthText.Text = MinutesText.Month(options);
        MonthText.SetResourceReference(TextBlock.ForegroundProperty, options.SpentUsd == null ? "Warning" : "Ink");
        LimitSave.IsEnabled = !saving && client.Connected && MinutesText.Limit(LimitBox.Text) != null;
        LimitForget.IsEnabled = !saving && client.Connected;
        Show(LimitForget, options.LimitUsd != null);
    }

    private static void Offer(ComboBox box, IReadOnlyList<Row>? rows, string id)
    {
        if (rows != null && !(box.ItemsSource is IEnumerable<Row> old && old.SequenceEqual(rows))) box.ItemsSource = rows;
        var row = box.Items.OfType<Row>().FirstOrDefault(item => item.Id == id);
        if (!Equals(box.SelectedItem, row)) box.SelectedItem = row;
    }

    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ProviderChosen(object sender, SelectionChangedEventArgs e)
    {
        if (drawing || ProviderBox.SelectedItem is not Row row) return;
        provider = row.Id;
        replacing = false;
        shown = null;
        KeyBox.Clear(); // Or the key of one service could be saved for another.
        PaidBox.IsChecked = false;
        ProblemText.Text = "";
        Draw();
    }

    private async void ModelChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!drawing && ModelsBox.SelectedItem is Row row) await Run(() => client.SetModelAsync(provider, row.Id));
    }

    private void OwnEdited(object sender, TextChangedEventArgs e) { if (!drawing && client != null) Draw(); }

    private async void SaveOwn(object sender, RoutedEventArgs e)
    {
        if (!await Run(() => client.SetModelAsync(provider, ModelBox.Text.Trim(), AddressBox.Text.Trim()))) return;
        shown = null; // The core cleans the address, so the field may differ from what is saved.
        Draw();
    }

    private async void ForgetOwn(object sender, RoutedEventArgs e) => await Run(() => client.SetModelAsync(provider, null));

    private async void Check(object sender, RoutedEventArgs e) => await Run(() => client.CheckModelAsync(provider));

    private async void PaceChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!drawing && client != null && PaceBox.SelectedItem is Row row)
            await Run(() => client.TuneMinutesAsync(everyS: int.Parse(row.Id)), LimitProblem);
    }

    private async void DetailChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!drawing && client != null && DetailBox.SelectedItem is Row row)
            await Run(() => client.TuneMinutesAsync(detail: row.Id), LimitProblem);
    }

    private void LimitEdited(object sender, TextChangedEventArgs e) { if (!drawing && client != null) Draw(); }

    private async void SaveLimit(object sender, RoutedEventArgs e)
    {
        if (MinutesText.Limit(LimitBox.Text) is { } usd && await Run(() => client.LimitSpendingAsync(usd), LimitProblem)) LimitBox.Clear();
    }

    private async void ForgetLimit(object sender, RoutedEventArgs e) => await Run(() => client.LimitSpendingAsync(null), LimitProblem);

    private void Edited(object sender, RoutedEventArgs e) { if (!drawing) Draw(); }

    private void Replace(object sender, RoutedEventArgs e)
    {
        replacing = true;
        Draw();
        KeyBox.Focus();
    }

    private async void Save(object sender, RoutedEventArgs e) => await Send(KeyBox.Password.Trim());

    private async void Forget(object sender, RoutedEventArgs e) => await Send(null);

    private async Task Send(string? key)
    {
        var address = Model is { Own: true } own ? own.Address : null;
        if (!await Run(() => client.SetModelKeyAsync(provider, key, PaidBox.IsChecked == true, key != null && RememberBox.IsChecked == true, address))) return;
        replacing = false;
        PaidBox.IsChecked = false;
        KeyBox.Clear();
        Draw();
    }

    /// <summary>False when the core refused. The reason is then on the screen.</summary>
    private async Task<bool> Run(Func<Task> command, TextBlock? problem = null)
    {
        problem ??= ProblemText;
        saving = true;
        problem.Text = "";
        Draw();
        var done = false;
        try
        {
            await command();
            done = true;
        }
        catch (CoreException error) { problem.Text = error.Message; }
        saving = false;
        Draw();
        return done;
    }

    private static string? KeyPage(string provider) => provider switch
    {
        "gemini" => "https://aistudio.google.com/apikey",
        "claude" => "https://platform.claude.com/settings/keys",
        "chatgpt" => "https://platform.openai.com/api-keys",
        _ => null,
    };

    private void OpenKeys(object sender, RoutedEventArgs e)
    {
        if (KeyPage(provider) is { } page) Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();
    }
}
