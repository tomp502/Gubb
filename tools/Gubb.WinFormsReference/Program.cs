using System.Drawing;
using System.Windows.Forms;

namespace Gubb.WinFormsReference;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!TryParseArguments(args, out bool comparison, out SystemColorMode colorMode, out bool help))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (help)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetColorMode(colorMode);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetDefaultFont(new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point));
        Application.Run(comparison ? new ReferenceForm() : new GalleryForm());
        return 0;
    }

    private const string Usage = "Usage: Gubb.WinFormsReference [--gallery | --comparison] [--light | --dark | --system] [--help]";

    private static bool TryParseArguments(string[] args, out bool comparison, out SystemColorMode colorMode, out bool help)
    {
        comparison = false;
        bool gallery = false;
        colorMode = SystemColorMode.Classic;
        help = false;
        bool colorModeSpecified = false;

        foreach (string argument in args)
        {
            switch (argument)
            {
                case "--comparison":
                    comparison = true;
                    break;
                case "--gallery":
                    gallery = true;
                    break;
                case "--light":
                case "--dark":
                case "--system":
                    if (colorModeSpecified)
                        return false;
                    colorModeSpecified = true;
                    colorMode = argument switch
                    {
                        "--dark" => SystemColorMode.Dark,
                        "--system" => SystemColorMode.System,
                        _ => SystemColorMode.Classic
                    };
                    break;
                case "--help":
                    help = true;
                    break;
                default:
                    return false;
            }
        }

        return !(comparison && gallery);
    }
}

internal sealed class ReferenceForm : Form
{
    private const int LogicalWidth = 800;
    private const int LogicalHeight = 500;
    private const int LogicalLeft = 18;
    private const int LogicalTop = 16;
    private const int LogicalFieldX = 120;
    private const int LogicalRowHeight = 25;
    private const int LogicalRowGap = 8;
    private const int LogicalButtonWidth = 75;
    private const int LogicalButtonHeight = 23;

    private readonly Label heading = new()
    {
        AutoSize = true,
        Text = "Settings",
        Font = new Font("Segoe UI", 15F, FontStyle.Regular, GraphicsUnit.Point),
        TabStop = false
    };

    private readonly Label nameLabel = NewLabel("Name");
    private readonly Label locationLabel = NewLabel("Location");
    private readonly Label lockedLabel = NewLabel("Locked");
    private readonly TextBox nameField = NewTextBox("Ada Lovelace", 0);
    private readonly TextBox locationField = NewTextBox("London", 1);
    private readonly TextBox lockedField = NewTextBox("Read-only state", 2);
    private readonly Button applyButton = NewButton("Apply", 3);
    private readonly Button resetButton = NewButton("Reset", 4);
    private readonly Button toggleButton = NewButton("Toggle fields", 5);
    private readonly Button unavailableButton = NewButton("Unavailable", 6);
    private readonly Label summary = NewLabel("Ready");

    private readonly string initialName = "Ada Lovelace";
    private readonly string initialLocation = "London";
    private bool controlsCreated;
    private bool sizingForDpi;

    internal ReferenceForm()
    {
        Text = "WinForms - reference";
        ClientSize = new Size(LogicalWidth, LogicalHeight);
        MinimumSize = new Size(320, 240);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;

        lockedField.Enabled = false;
        unavailableButton.Enabled = false;

        applyButton.Click += (_, _) => Apply();
        resetButton.Click += (_, _) => ResetFields();
        toggleButton.Click += (_, _) => ToggleFields();

        Controls.AddRange(
        [
            heading,
            nameLabel, nameField,
            locationLabel, locationField,
            lockedLabel, lockedField,
            applyButton, resetButton, toggleButton, unavailableButton,
            summary
        ]);

        controlsCreated = true;
        Shown += (_, _) => WriteComparisonDetails("Shown");
        DpiChanged += (_, _) =>
        {
            SetLogicalClientSize();
            LayoutForDpi();
            WriteComparisonDetails("DpiChanged");
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        SetLogicalClientSize();
        LayoutForDpi();
        base.OnLoad(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (controlsCreated && !sizingForDpi)
            LayoutForDpi();
    }

    private static Label NewLabel(string text) => new()
    {
        AutoSize = true,
        Text = text,
        TabStop = false
    };

    private static TextBox NewTextBox(string text, int tabIndex) => new()
    {
        AutoSize = true,
        Text = text,
        TabIndex = tabIndex
    };

    private static Button NewButton(string text, int tabIndex) => new()
    {
        Text = text,
        TabIndex = tabIndex,
        UseVisualStyleBackColor = true
    };

    private void Apply() => summary.Text = $"Applied: {nameField.Text} / {locationField.Text}";

    private void ResetFields()
    {
        nameField.Text = initialName;
        locationField.Text = initialLocation;
        SetFieldsEnabled(true);
        summary.Text = "Original values restored.";
    }

    private void ToggleFields()
    {
        bool enabled = !nameField.Enabled;
        SetFieldsEnabled(enabled);
        summary.Text = enabled ? "Fields enabled." : "Fields disabled.";
    }

    private void SetFieldsEnabled(bool enabled)
    {
        nameField.Enabled = enabled;
        locationField.Enabled = enabled;
        applyButton.Enabled = enabled;
    }

    private void SetLogicalClientSize()
    {
        sizingForDpi = true;
        try
        {
            ClientSize = new Size(Scale(LogicalWidth), Scale(LogicalHeight));
        }
        finally
        {
            sizingForDpi = false;
        }
    }

    private void LayoutForDpi()
    {
        int left = Scale(LogicalLeft);
        int fieldX = Scale(LogicalFieldX);
        int rowHeight = Scale(LogicalRowHeight);
        int rowGap = Scale(LogicalRowGap);
        int textWidth = Math.Max(0, ClientSize.Width - fieldX - left);

        heading.Location = new Point(left, Scale(LogicalTop));
        PlaceField(nameLabel, nameField, 0);
        PlaceField(locationLabel, locationField, 1);
        PlaceField(lockedLabel, lockedField, 2);

        int buttonY = Scale(167);
        int buttonGap = Scale(8);
        int buttonHeight = Scale(LogicalButtonHeight);
        Button[] buttons = [applyButton, resetButton, toggleButton, unavailableButton];
        int buttonX = left;
        foreach (Button button in buttons)
        {
            Size preferred = button.GetPreferredSize(Size.Empty);
            int width = Math.Max(Scale(LogicalButtonWidth), preferred.Width);
            button.SetBounds(buttonX, buttonY, width, buttonHeight);
            buttonX += width + buttonGap;
        }

        summary.Location = new Point(left, Scale(204));

        void PlaceField(Label label, TextBox field, int row)
        {
            int rowY = Scale(58) + row * (rowHeight + rowGap);
            int fieldHeight = field.PreferredHeight;
            int fieldY = rowY + (rowHeight - fieldHeight) / 2;
            label.Location = new Point(left, rowY + (rowHeight - label.PreferredHeight) / 2);
            field.SetBounds(fieldX, fieldY, textWidth, fieldHeight);
        }
    }

    private int Scale(int logical) => (int)Math.Round(logical * DeviceDpi / 96.0);

    private void WriteComparisonDetails(string reason)
    {
        Console.WriteLine($"[{reason}] DeviceDpi={DeviceDpi}; ClientSize={ClientSize}; FormFont={Font}");
        foreach (Control control in Controls)
        {
            string preferredHeight = control is TextBox textBox ? $"; PreferredHeight={textBox.PreferredHeight}" : string.Empty;
            Console.WriteLine($"  {control.GetType().Name} '{control.Text}': Bounds={control.Bounds}; Font={control.Font}{preferredHeight}");
        }
    }
}
