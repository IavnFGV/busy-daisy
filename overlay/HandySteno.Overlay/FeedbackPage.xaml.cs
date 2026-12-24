using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BusyGarden.Support;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>A message to the developer. What is shown before sending is exactly what is sent.</summary>
public partial class FeedbackPage : UserControl
{
    private Feedback? feedback;
    private byte[]? report; // Built once for the current text, so a repeated attempt is recognised by the server.
    private string? file;
    private readonly List<Screenshot> pictures = [];
    private Screenshot? viewed;

    public event Action? Sent;

    public FeedbackPage() => InitializeComponent();

    public void Use(CallSupport support)
    {
        feedback = support.Feedback;
        MessageBox.MaxLength = Feedback.MaxText;
        Draw();
    }

    /// <param name="message">Goes before what the user has already written.</param>
    public void Problem(string? message = null)
    {
        if (!Form.IsEnabled) return; // Still sending.
        ProblemChoice.IsChecked = true;
        if (message != null && !MessageBox.Text.Contains(message))
            MessageBox.Text = MessageBox.Text.Trim() == "" ? message : $"{message}\n\n{MessageBox.Text}";
        ShowForm();
        ShowMessage();
    }

    internal bool FocusCurrent()
    {
        if (Viewer.IsVisible) return ViewerBack.Focus();
        if (Finished.IsVisible) return AgainButton.Focus();
        return PreviewBox.IsVisible ? PreviewBox.Focus() : MessageBox.Focus();
    }

    private void Draw()
    {
        if (feedback == null) return; // Still being created from XAML.
        var preview = PreviewBox.Visibility == Visibility.Visible;
        AutomationProperties.SetName(MessageBox, ProblemChoice.IsChecked == true ? "Что случилось" : "Что предлагаете");
        PreviewButton.Content = preview ? "Вернуться к сообщению" : "Посмотреть, что уйдёт";
        SendButton.Content = !Form.IsEnabled ? "Отправляем…" : feedback.CanSend ? "Отправить" : "Сохранить в файл";
        SendButton.ToolTip = feedback.CanSend ? null : "Эта сборка сделана вручную, отправка в ней не подключена";
        SendButton.IsEnabled = Form.IsEnabled && (!string.IsNullOrWhiteSpace(MessageBox.Text) || pictures.Count > 0);
        AttachButton.IsEnabled = pictures.Count < Feedback.MaxPictures;
        Details.Visibility = preview ? Visibility.Collapsed : Visibility.Visible; // The room goes to what is being sent.
    }

    private void Edited(object sender, RoutedEventArgs e)
    {
        (report, file) = (null, null);
        if (feedback == null) return; // Still being created from XAML.
        Tell(null);
        ShowMessage();
    }

    private void ShowMessage()
    {
        PreviewBox.Visibility = Visibility.Collapsed;
        MessageBox.Visibility = Visibility.Visible;
        Draw();
    }

    internal byte[] Report() => report ??= feedback!.Build(ProblemChoice.IsChecked == true, MessageBox.Text, ContactBox.Text,
        [.. pictures.Select(picture => picture.Data)]);

    private void Attach(object sender, RoutedEventArgs e) =>
        Add([.. Screenshot.Pick(Window.GetWindow(this)!).Select(path => (Func<Screenshot>)(() => Screenshot.FromFile(path)))]);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var paste = e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift;
        if (!paste || !Form.IsVisible || !Form.IsEnabled || !Screenshot.InClipboard()) return;
        e.Handled = true;
        try { Add(Screenshot.FromClipboard()); }
        catch (ScreenshotException error) { Tell(error.Message); }
    }

    internal void Add(IReadOnlyList<Func<Screenshot>> added)
    {
        if (added.Count == 0) return;
        string? problem = null;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var read in added)
            {
                if (pictures.Count == Feedback.MaxPictures)
                {
                    problem = "Можно приложить не больше пяти скриншотов, остальные не добавлены.";
                    break;
                }
                try { pictures.Add(read()); }
                catch (ScreenshotException error) { problem = error.Message; }
            }
        }
        finally { Mouse.OverrideCursor = null; }
        PicturesChanged();
        if (problem != null) Tell(problem);
        else Fits();
    }

    private void PicturesChanged()
    {
        PictureList.Children.Clear();
        for (var i = 0; i < pictures.Count; i++)
        {
            var picture = pictures[i];
            var open = new Button { Style = (Style)FindResource("Plain"), ToolTip = "Посмотреть крупно" };
            var frame = new Border
            {
                Width = 64, Height = 44, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
                Background = new ImageBrush(picture.Picture) { Stretch = Stretch.UniformToFill },
            };
            RenderOptions.SetBitmapScalingMode(frame, BitmapScalingMode.HighQuality);
            frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            open.Content = frame;
            AutomationProperties.SetName(open, $"Скриншот {i + 1}, посмотреть крупно");
            open.Click += (_, _) => View(picture);
            var remove = new Button { Style = (Style)FindResource("Quiet"), Content = "Убрать", MinHeight = 28, Padding = new Thickness(0) };
            AutomationProperties.SetName(remove, $"Убрать скриншот {i + 1}");
            remove.Click += (_, _) => Remove(picture);
            PictureList.Children.Add(new StackPanel { Width = 64, Margin = new Thickness(0, 0, 8, 0), Children = { open, remove } });
        }
        PicturesPanel.Visibility = pictures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Edited(this, new RoutedEventArgs());
    }

    private void Remove(Screenshot picture)
    {
        pictures.Remove(picture);
        PicturesChanged();
        if (pictures.Count > 0) Fits();
        MessageBox.Focus();
    }

    private void View(Screenshot picture)
    {
        viewed = picture;
        ViewerImage.Source = picture.Picture;
        Page.Visibility = Visibility.Collapsed;
        Viewer.Visibility = Visibility.Visible;
        ViewerBack.Focus();
    }

    /// <summary>False when no picture is shown large.</summary>
    internal bool CloseViewer()
    {
        if (viewed == null) return false;
        viewed = null;
        ViewerImage.Source = null;
        Viewer.Visibility = Visibility.Collapsed;
        Page.Visibility = Visibility.Visible;
        FocusCurrent();
        return true;
    }

    private void CloseViewer(object sender, RoutedEventArgs e) => CloseViewer();

    private void RemoveViewed(object sender, RoutedEventArgs e)
    {
        var picture = viewed;
        CloseViewer();
        if (picture != null) Remove(picture);
    }

    /// <summary>A file on the disk may be of any size, only sending has a limit.</summary>
    private bool Fits()
    {
        if (!feedback!.CanSend || pictures.Count == 0 || !Feedback.TooLarge(Report())) return true;
        Tell($"Вместе получилось {Report().Length / 1_000_000.0:0.#} МБ, а отправить можно не больше 20. Уберите один скриншот.");
        return false;
    }

    private void Tell(string? problem)
    {
        Notice.Text = problem ?? "";
        Notice.Visibility = problem != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fit(object sender, SizeChangedEventArgs e) =>
        Form.Height = Math.Max(Scroll.ActualHeight, Kinds.ActualHeight + Kinds.Margin.Bottom + Below.ActualHeight + MessageBox.MinHeight);

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        var show = PreviewBox.Visibility != Visibility.Visible;
        if (show) PreviewBox.Text = Feedback.Describe(Report());
        PreviewBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MessageBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        Draw();
    }

    private async void Send(object sender, RoutedEventArgs e)
    {
        if (!Fits()) return;
        var sending = Report();
        if (!feedback!.CanSend)
        {
            file = null; // Earlier saved messages are the user's now.
            Keep(sending, "Сообщение сохранено. Передайте этот файл разработчику.");
            return;
        }
        Form.IsEnabled = false;
        Draw();
        file = Store(sending); // Closing the window while sending must not lose the message.
        try
        {
            await feedback.SendAsync(sending);
            Forget();
            Finish("Отправлено. Спасибо!", sent: true);
        }
        catch (SendException error)
        {
            Keep(sending, $"{error.Message} Сообщение сохранено в файл, его можно передать разработчику самому.");
        }
        finally
        {
            Form.IsEnabled = true;
            Draw();
        }
    }

    private void Keep(byte[] sending, string message)
    {
        file ??= Store(sending);
        Finish(file != null ? message : "Не удалось ни отправить, ни сохранить сообщение. Всё осталось в форме.", sent: false);
    }

    private string? Store(byte[] sending)
    {
        Forget(); // The same message from the previous attempt.
        try { return feedback!.Save(sending); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Forget()
    {
        try { if (file != null) File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // An extra copy does no harm.
        file = null;
    }

    private void Finish(string message, bool sent)
    {
        if (sent)
        {
            file = null;
            MessageBox.Clear();
            pictures.Clear();
            PicturesChanged();
        }
        FinishedText.Text = message;
        FinishedText.SetResourceReference(TextBlock.ForegroundProperty, !sent && file == null ? "Warning" : "Ink");
        AgainButton.Content = sent ? "Написать ещё" : "Вернуться к сообщению";
        FileButton.Visibility = file != null ? Visibility.Visible : Visibility.Collapsed;
        Page.Visibility = Visibility.Collapsed;
        Finished.Visibility = Visibility.Visible;
        if (sent) Sent?.Invoke();
    }

    private void ShowForm()
    {
        CloseViewer();
        Finished.Visibility = Visibility.Collapsed;
        Page.Visibility = Visibility.Visible;
    }

    private void Again(object sender, RoutedEventArgs e)
    {
        ShowForm();
        MessageBox.Focus();
    }

    private void ShowFile(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose();
}
