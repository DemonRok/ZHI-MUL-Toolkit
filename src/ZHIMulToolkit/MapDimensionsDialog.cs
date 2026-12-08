using ZHIMulToolkit.Core.Maps;

namespace ZHIMulToolkit;

internal sealed class MapDimensionsDialog : Form
{
    private readonly NumericUpDown _width = new() { Minimum = 8, Maximum = 32768, Increment = 8, ThousandsSeparator = true, Width = 150 };
    private readonly NumericUpDown _height = new() { Minimum = 8, Maximum = 32768, Increment = 8, ThousandsSeparator = true, Width = 150 };

    public MapDimensionsDialog(MapDimensions? initial)
    {
        Text = "Custom map dimensions";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(360, 150);
        if (initial is not null)
        {
            _width.Value = initial.WidthTiles;
            _height.Value = initial.HeightTiles;
        }

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 3 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = "Width in tiles (multiple of 8)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        table.Controls.Add(_width, 1, 0);
        table.Controls.Add(new Label { Text = "Height in tiles (multiple of 8)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        table.Controls.Add(_height, 1, 1);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        table.Controls.Add(buttons, 0, 2);
        table.SetColumnSpan(buttons, 2);
        Controls.Add(table);
        AcceptButton = ok;
        CancelButton = cancel;
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            if ((int)_width.Value % MapDimensions.TilesPerBlock != 0 || (int)_height.Value % MapDimensions.TilesPerBlock != 0)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Width and height must both be divisible by 8.", "Invalid dimensions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }

    public MapDimensions Dimensions => MapDimensions.Create((int)_width.Value, (int)_height.Value);
}
