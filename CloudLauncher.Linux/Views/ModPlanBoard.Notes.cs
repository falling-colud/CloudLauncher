using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// Editing a note on the card itself: the title and the text become two fields in place, and clicking
// away (or Esc) commits them as one undo step.
public sealed partial class ModPlanBoard
{
    private void BeginEditNote(PlanNode node)
    {
        if (_nodeEls.GetValueOrDefault(node.Id) is not Border card) { _ = EditNoteAsync(node); return; }

        // A note showing only its title is far too short to edit in; give the editor room until it commits.
        if (card.Height < NoteH) card.Height = NoteH;

        var title = new TextBox
        {
            Text = node.Title, FontWeight = FontWeight.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(6, 4), Watermark = "Title"
        };
        var body = new TextBox
        {
            Text = node.Body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 4),
            VerticalContentAlignment = VerticalAlignment.Top, Watermark = "Description"
        };
        var dock = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(title, Dock.Top);
        dock.Children.Add(title);
        dock.Children.Add(body);
        card.Child = dock;
        card.Cursor = new Cursor(StandardCursorType.Arrow);

        var committed = false;
        void CommitNote()
        {
            if (committed) return;
            committed = true;
            node.Title = (title.Text ?? "").Trim();
            node.Body = (body.Text ?? "").TrimEnd();
            Commit(); // persist + undo checkpoint
            Rebuild();
        }

        card.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsKeyboardFocusWithinProperty && e.NewValue is false) CommitNote();
        };
        void OnKey(object? s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CommitNote(); _viewport.Focus(); }
            else if (e.Key == Key.Tab && ReferenceEquals(s, title)) { e.Handled = true; body.Focus(); }
        }
        title.KeyDown += OnKey;
        body.KeyDown += OnKey;

        Dispatcher.UIThread.Post(() =>
        {
            if (node.Title.Length == 0) { title.Focus(); title.SelectAll(); }
            else { body.Focus(); body.CaretIndex = (body.Text ?? "").Length; }
        }, DispatcherPriority.Input);
    }
}
