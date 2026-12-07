using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Retail.Pos.Windows;

public sealed class SearchableComboBox : ComboBox
{
    private TextBox? editor;
    private object? previousSelection;
    private bool filtering, updating, selectionChanging;

    public SearchableComboBox()
    {
        IsEditable = true;
        IsTextSearchEnabled = false;
        StaysOpenOnEdit = true;
    }

    public override void OnApplyTemplate()
    {
        if (editor is not null) editor.TextChanged -= OnSearchTextChanged;
        base.OnApplyTemplate();
        editor = GetTemplateChild("PART_EditableTextBox") as TextBox;
        if (editor is not null) editor.TextChanged += OnSearchTextChanged;
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        selectionChanging = true;
        try { base.OnSelectionChanged(e); }
        finally { selectionChanging = false; }
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        FinishSearch();
        base.OnDropDownClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (filtering && e.Key == Key.Escape)
        {
            FinishSearch(cancel: true);
            IsDropDownOpen = false;
            e.Handled = true;
            return;
        }

        if (filtering && e.Key == Key.Enter && SelectedItem is null && Items.Count == 1)
        {
            SelectedIndex = 0;
            IsDropDownOpen = false;
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (editor is null || updating || selectionChanging || !editor.IsKeyboardFocusWithin || !Items.CanFilter) return;

        var query = editor.Text;
        var selected = SelectedItem;
        if (selected is not null && query == Caption(selected)) return;

        if (!filtering)
        {
            previousSelection = selected;
            filtering = true;
        }

        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var caret = editor.CaretIndex;
        updating = true;
        try
        {
            Items.Filter = tokens.Length == 0 ? null : item => tokens.All(token =>
                Caption(item).Contains(token, StringComparison.CurrentCultureIgnoreCase));
            IsDropDownOpen = true;
            editor.Text = query;
            editor.CaretIndex = Math.Min(caret, query.Length);
        }
        finally { updating = false; }
    }

    private void FinishSearch(bool cancel = false)
    {
        if (!filtering || updating) return;
        var selected = cancel ? previousSelection : SelectedItem ?? previousSelection;
        updating = true;
        try
        {
            filtering = false;
            previousSelection = null;
            Items.Filter = null;
            if (selected is not null && Items.Contains(selected)) SelectedItem = selected;
            Text = SelectedItem is { } item ? Caption(item) : "";
        }
        finally { updating = false; }
    }

    private static string Caption(object item) => item switch
    {
        Product product => product.Label,
        ComboBoxItem option => option.Content?.ToString() ?? "",
        _ => item.ToString() ?? ""
    };
}
