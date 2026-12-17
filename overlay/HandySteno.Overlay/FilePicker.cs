using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>Ways to show a file to the program: the window of Windows and dragging.</summary>
internal static class FilePicker
{
    public static string? Pick(Window owner, string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = FileText.Filter };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    /// <param name="problem">Told in words why nothing has been taken.</param>
    public static void AcceptDrops(UIElement place, Action<string> take, Action<string> problem)
    {
        place.AllowDrop = true;
        // A wrong file is accepted too, or the user would see only a crossed circle.
        place.DragOver += (_, e) =>
        {
            e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
                : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : e.AllowedEffects & DragDropEffects.Link;
            e.Handled = true;
        };
        place.Drop += (_, e) =>
        {
            e.Handled = true;
            var (path, why) = FileText.Choose(e.Data.GetData(DataFormats.FileDrop) as string[] ?? [], Directory.Exists);
            // Explorer waits until this returns.
            place.Dispatcher.BeginInvoke(() =>
            {
                if (path != null) take(path);
                else problem(why!);
            });
        };
    }
}
