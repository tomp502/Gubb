using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace Gubb.WinFormsReference;

internal sealed class GalleryForm : Form
{
    private readonly StatusStrip statusStrip = new();
    private readonly ToolStripStatusLabel statusLabel = new("Ready");
    private readonly ToolTip toolTip = new();
    private readonly System.ComponentModel.Container components = new();
    private readonly GallerySettings settings = new();
    private readonly Image rasterSample = LoadRasterSample();

    internal GalleryForm()
    {
        Text = $"WinForms controls gallery - {(Application.IsDarkModeEnabled ? "Dark" : "Light")}";
        ClientSize = new Size(1040, 720);
        MinimumSize = new Size(760, 540);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        components.Add(toolTip);

        MenuStrip menuStrip = CreateMenuStrip();
        ToolStrip toolStrip = CreateToolStrip();
        TabControl tabs = new() { Name = "galleryTabs", Dock = DockStyle.Fill };
        tabs.TabPages.Add(CreateInputsPage());
        tabs.TabPages.Add(CreateCollectionsPage());
        tabs.TabPages.Add(CreateTablePage());
        tabs.TabPages.Add(CreateNavigationPage());
        tabs.TabPages.Add(CreateAdditionalControlsPage());
        tabs.SelectedIndexChanged += (_, _) => SetStatus($"Showing {tabs.SelectedTab?.Text}.");

        statusStrip.Items.Add(statusLabel);
        statusStrip.Dock = DockStyle.Fill;

        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(menuStrip, 0, 0);
        layout.Controls.Add(toolStrip, 0, 1);
        layout.Controls.Add(tabs, 0, 2);
        layout.Controls.Add(statusStrip, 0, 3);
        MainMenuStrip = menuStrip;
        Controls.Add(layout);

        Shown += (_, _) => WriteComparisonDetails();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            components.Dispose();
            rasterSample.Dispose();
        }
        base.Dispose(disposing);
    }

    private MenuStrip CreateMenuStrip()
    {
        ToolStripMenuItem sampleMenu = new("Sample");
        sampleMenu.DropDownItems.Add("Describe sample", null, (_, _) => SetStatus("Local WinForms control gallery."));
        sampleMenu.DropDownItems.Add("Close", null, (_, _) => Close());

        ToolStripMenuItem viewMenu = new("View");
        viewMenu.DropDownItems.Add("Inputs", null, (_, _) => SelectPage(0));
        viewMenu.DropDownItems.Add("Collections", null, (_, _) => SelectPage(1));
        viewMenu.DropDownItems.Add("Table", null, (_, _) => SelectPage(2));
        viewMenu.DropDownItems.Add("Navigation & details", null, (_, _) => SelectPage(3));
        viewMenu.DropDownItems.Add("Additional controls", null, (_, _) => SelectPage(4));

        MenuStrip menuStrip = new() { Dock = DockStyle.Fill };
        menuStrip.Items.AddRange([sampleMenu, viewMenu]);
        return menuStrip;
    }

    private ToolStrip CreateToolStrip()
    {
        ToolStrip toolStrip = new() { Dock = DockStyle.Fill, GripStyle = ToolStripGripStyle.Hidden };
        ToolStripButton readyButton = new("Set ready") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        ToolStripButton selectionButton = new("Show selection") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        readyButton.Click += (_, _) => SetStatus("Ready.");
        selectionButton.Click += (_, _) => SetStatus("ToolStrip action selected.");
        toolStrip.Items.AddRange([readyButton, selectionButton, new ToolStripSeparator()]);
        readyButton.ToolTipText = "Set the status text to Ready.";
        return toolStrip;
    }

    private TabPage CreateInputsPage()
    {
        FlowLayoutPanel left = NewColumn();
        FlowLayoutPanel right = NewColumn();

        TextBox name = new() { Text = "Ada Lovelace", Width = 280 };
        TextBox multiline = new()
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Text = "A multiline text box.\r\nEach line remains editable.",
            Width = 280,
            Height = 62
        };
        TextBox password = new() { UseSystemPasswordChar = true, Text = "sample password", Width = 280 };
        TextBox readOnly = new() { ReadOnly = true, Text = "Read-only text", Width = 280 };
        TextBox disabled = new() { Enabled = false, Text = "Disabled text", Width = 280 };
        RichTextBox richText = new()
        {
            DetectUrls = false,
            Text = "Editable rich text note.\r\nFormatting tools are not required for this sample.",
            Width = 280,
            Height = 76
        };
        Button apply = NewButton("Apply values");
        Button reset = NewButton("Reset values");
        apply.Click += (_, _) => SetStatus($"Applied {name.Text}.");
        reset.Click += (_, _) =>
        {
            name.Text = "Ada Lovelace";
            multiline.Text = "A multiline text box.\r\nEach line remains editable.";
            SetStatus("Input values restored.");
        };
        left.Controls.Add(CreateGroup("Text and buttons",
            Field("Name", name), Field("Multiline", multiline), Field("Password", password),
            Field("Read-only", readOnly), Field("Disabled", disabled), Field("RichTextBox", richText),
            ButtonRow(apply, reset)));

        CheckBox uncheckedBox = new() { Text = "Unchecked", AutoSize = true };
        CheckBox checkedBox = new() { Text = "Checked", AutoSize = true, Checked = true };
        CheckBox mixedBox = new() { Text = "Mixed state", AutoSize = true, ThreeState = true, CheckState = CheckState.Indeterminate };
        CheckBox disabledBox = new() { Text = "Disabled and checked", AutoSize = true, Enabled = false, Checked = true };
        RadioButton firstRadio = new() { Text = "First option", AutoSize = true, Checked = true };
        RadioButton secondRadio = new() { Text = "Second option", AutoSize = true };
        foreach (CheckBox box in new[] { uncheckedBox, checkedBox, mixedBox, disabledBox })
            box.CheckStateChanged += (_, _) => SetStatus($"{box.Text}: {box.CheckState}.");
        firstRadio.CheckedChanged += (_, _) => { if (firstRadio.Checked) SetStatus("First radio option selected."); };
        secondRadio.CheckedChanged += (_, _) => { if (secondRadio.Checked) SetStatus("Second radio option selected."); };
        left.Controls.Add(CreateGroup("Check boxes and radio buttons",
            uncheckedBox, checkedBox, mixedBox, disabledBox,
            new Label { Text = "Radio group", AutoSize = true }, firstRadio, secondRadio));

        ComboBox editable = NewComboBox(ComboBoxStyle.DropDown, "London", "Paris", "New York", "Tokyo");
        ComboBox selection = NewComboBox(ComboBoxStyle.DropDownList, "Standard", "Compact", "Detailed");
        editable.SelectedIndexChanged += (_, _) => SetStatus($"Editable combo selection: {editable.Text}.");
        selection.SelectedIndexChanged += (_, _) => SetStatus($"Display mode: {selection.Text}.");
        NumericUpDown numeric = new() { Minimum = 0, Maximum = 100, Value = 42, Width = 130 };
        numeric.ValueChanged += (_, _) => SetStatus($"Numeric value: {numeric.Value}.");
        right.Controls.Add(CreateGroup("Selection and number",
            Field("Editable combo", editable), Field("Drop-down list", selection), Field("Quantity", numeric)));

        DateTime sampleDate = new(2026, 10, 24);
        DateTimePicker datePicker = new() { Format = DateTimePickerFormat.Short, Width = 150, Value = sampleDate };
        MonthCalendar calendar = new() { MaxSelectionCount = 1, ShowToday = true, ShowTodayCircle = true };
        calendar.SetDate(sampleDate);
        datePicker.ValueChanged += (_, _) => SetStatus($"Date: {datePicker.Value:d}.");
        calendar.DateSelected += (_, e) => SetStatus($"Calendar date: {e.Start:d}.");
        right.Controls.Add(CreateGroup("Date controls", Field("Date picker", datePicker), calendar));

        TrackBar trackBar = new() { Minimum = 0, Maximum = 100, TickFrequency = 25, Value = 40, Width = 280 };
        ProgressBar progress = new() { Minimum = 0, Maximum = 100, Value = 40, Width = 280, Height = 22 };
        trackBar.Scroll += (_, _) =>
        {
            progress.Value = trackBar.Value;
            SetStatus($"TrackBar value: {trackBar.Value}; progress updated.");
        };
        right.Controls.Add(CreateGroup("Range and progress", Field("Value", trackBar), progress));

        LinkLabel link = new() { Text = "Show local link action", AutoSize = true };
        link.LinkClicked += (_, _) => SetStatus("LinkLabel activated; no browser was opened.");
        right.Controls.Add(CreateGroup("Link", link));

        return CreateTwoColumnPage("Inputs", left, right);
    }

    private TabPage CreateCollectionsPage()
    {
        FlowLayoutPanel left = NewColumn();
        FlowLayoutPanel right = NewColumn();

        ListBox listBox = new() { Width = 420, Height = 150 };
        listBox.Items.AddRange(["Ada Lovelace", "Grace Hopper", "Katherine Johnson", "Alan Turing"]);
        listBox.SelectedIndexChanged += (_, _) => SetStatus($"List selection: {listBox.SelectedItem ?? "(none)"}.");
        left.Controls.Add(CreateGroup("ListBox", listBox));

        CheckedListBox checkedList = new() { Width = 420, Height = 150, CheckOnClick = true };
        checkedList.Items.AddRange(["Compiler", "Renderer", "Windowing", "Input"]);
        checkedList.SetItemChecked(0, true);
        checkedList.SetItemChecked(2, true);
        checkedList.ItemCheck += (_, e) => SetStatus($"Checklist item {checkedList.Items[e.Index]} will become {e.NewValue}.");
        left.Controls.Add(CreateGroup("CheckedListBox", checkedList));

        ListView listView = new()
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
            Width = 420,
            Height = 190
        };
        listView.Columns.Add("Control", 145);
        listView.Columns.Add("Group", 115);
        listView.Columns.Add("State", 115);
        listView.Items.Add(new ListViewItem(["TextBox", "Inputs", "Editable"]));
        listView.Items.Add(new ListViewItem(["TreeView", "Collections", "Nested"]));
        listView.Items.Add(new ListViewItem(["DataGridView", "Table", "Bound"]));
        listView.SelectedIndexChanged += (_, _) =>
        {
            if (listView.SelectedItems.Count > 0)
                SetStatus($"ListView selection: {listView.SelectedItems[0].Text}.");
        };
        right.Controls.Add(CreateGroup("ListView details", listView));

        TreeView treeView = new() { Width = 420, Height = 220, HideSelection = false };
        TreeNode inputsNode = treeView.Nodes.Add("Inputs");
        inputsNode.Nodes.Add("Text controls");
        inputsNode.Nodes.Add("Choice controls");
        TreeNode collectionNode = treeView.Nodes.Add("Collections");
        collectionNode.Nodes.Add("Lists");
        collectionNode.Nodes.Add("Tree view");
        treeView.Nodes.Add("Tables").Nodes.Add("Sample records");
        treeView.ExpandAll();
        treeView.AfterSelect += (_, e) => SetStatus($"Tree selection: {e.Node?.Text ?? "(none)"}.");
        right.Controls.Add(CreateGroup("TreeView", treeView));

        return CreateTwoColumnPage("Collections", left, right);
    }

    private TabPage CreateTablePage()
    {
        BindingList<SampleRecord> records = new()
        {
            new SampleRecord { Name = "Ada Lovelace", City = "London", Active = true, Score = 98 },
            new SampleRecord { Name = "Grace Hopper", City = "Arlington", Active = true, Score = 94 },
            new SampleRecord { Name = "Katherine Johnson", City = "Hampton", Active = false, Score = 96 },
            new SampleRecord { Name = "Alan Turing", City = "Manchester", Active = true, Score = 92 }
        };
        DataGridView grid = new()
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            DataSource = records,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        grid.CellEndEdit += (_, e) => SetStatus($"Updated {grid.Columns[e.ColumnIndex].HeaderText} for row {e.RowIndex + 1}.");
        grid.SelectionChanged += (_, _) =>
        {
            if (grid.CurrentRow?.DataBoundItem is SampleRecord record)
                SetStatus($"Selected record: {record.Name}.");
        };

        TabPage page = new("Table") { Padding = new Padding(12) };
        page.Controls.Add(grid);
        return page;
    }

    private TabPage CreateNavigationPage()
    {
        SplitContainer split = new()
        {
            Dock = DockStyle.Fill,
            Size = new Size(980, 550),
            Orientation = Orientation.Vertical,
            SplitterDistance = 500,
            Panel1MinSize = 300,
            Panel2MinSize = 250
        };

        TabControl innerTabs = new() { Dock = DockStyle.Fill };
        TabPage overviewPage = new("General");
        GroupBox panelGroup = new() { Text = "Panel inside a GroupBox", Dock = DockStyle.Fill, Padding = new Padding(10) };
        Panel panel = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
        Label panelText = new() { Text = "This is a stock Panel.", AutoSize = true, Location = new Point(12, 12) };
        Button panelButton = NewButton("Update status");
        panelButton.Location = new Point(12, 45);
        panelButton.Click += (_, _) => SetStatus("Panel button clicked.");
        panel.Controls.AddRange([panelText, panelButton]);
        ContextMenuStrip contextMenu = new();
        components.Add(contextMenu);
        contextMenu.Items.Add("Describe panel", null, (_, _) => SetStatus("Panel context menu action selected."));
        contextMenu.Items.Add("Clear status", null, (_, _) => SetStatus("Ready."));
        panel.ContextMenuStrip = contextMenu;
        panelGroup.Controls.Add(panel);
        overviewPage.Controls.Add(panelGroup);

        TabPage secondPage = new("Appearance");
        FlowLayoutPanel moreFlow = new() { Dock = DockStyle.Fill, Padding = new Padding(12), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        Button moreButton = NewButton("Sample action");
        moreButton.Click += (_, _) => SetStatus("Inner tab action selected.");
        CheckBox moreCheck = new() { Text = "Enable sample option", AutoSize = true, Checked = true };
        moreCheck.CheckedChanged += (_, _) => SetStatus($"Inner option {(moreCheck.Checked ? "enabled" : "disabled")}.");
        moreFlow.Controls.AddRange([new Label { Text = "Appearance options in a nested TabControl page.", AutoSize = true }, moreButton, moreCheck]);
        secondPage.Controls.Add(moreFlow);
        innerTabs.TabPages.AddRange([overviewPage, secondPage]);
        innerTabs.SelectedIndexChanged += (_, _) => SetStatus($"Inner tab: {innerTabs.SelectedTab?.Text}.");
        split.Panel1.Controls.Add(innerTabs);

        PropertyGrid propertyGrid = new()
        {
            Dock = DockStyle.Fill,
            SelectedObject = settings,
            HelpVisible = true,
            ToolbarVisible = true
        };
        propertyGrid.PropertyValueChanged += (_, e) => SetStatus($"Setting changed: {e.ChangedItem?.Label ?? "(unknown)"}.");
        split.Panel2.Controls.Add(propertyGrid);

        toolTip.SetToolTip(panelButton, "Update the gallery status strip.");
        TabPage page = new("Navigation & details") { Padding = new Padding(12) };
        page.Controls.Add(split);
        return page;
    }

    private TabPage CreateAdditionalControlsPage()
    {
        FlowLayoutPanel left = NewColumn();
        FlowLayoutPanel right = NewColumn();

        DomainUpDown domain = new() { Width = 180, ReadOnly = true };
        domain.Items.AddRange(new object[] { "One", "Two", "Two", "Three" });
        domain.SelectedIndex = 2;
        domain.SelectedItemChanged += (_, _) => SetStatus($"Domain item: {domain.SelectedItem ?? "(none)"}.");
        DateTimePicker time = new()
        {
            Format = DateTimePickerFormat.Time,
            ShowUpDown = true,
            Width = 120,
            Value = new DateTime(2026, 10, 24, 9, 30, 0)
        };
        time.ValueChanged += (_, _) => SetStatus($"Time: {time.Value:t}.");
        left.Controls.Add(CreateGroup("Domain and time", Field("Domain item", domain), Field("Time", time)));

        HScrollBar horizontal = new() { Minimum = 0, Maximum = 209, LargeChange = 10, SmallChange = 5, Value = 0, Width = 280, Height = 14 };
        VScrollBar vertical = new() { Minimum = 0, Maximum = 209, LargeChange = 10, SmallChange = 5, Value = 0, Width = 14, Height = 160 };
        horizontal.Scroll += (_, _) => SetStatus($"Horizontal scrollbar: {horizontal.Value}.");
        vertical.Scroll += (_, _) => SetStatus($"Vertical scrollbar: {vertical.Value}.");
        Panel viewport = CreateScrollableSamplePanel();
        viewport.AutoScrollMinSize = new Size(480, 360);
        viewport.Controls.Add(new Label
        {
            Text = "One wide and tall authored content element is clipped by the viewport.",
            AutoSize = false,
            Size = new Size(480, 360),
            TextAlign = ContentAlignment.TopLeft
        });
        TableLayoutPanel scrollLayout = new()
        {
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        scrollLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));
        scrollLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 14));
        scrollLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        scrollLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
        scrollLayout.Controls.Add(horizontal, 0, 0);
        scrollLayout.Controls.Add(vertical, 1, 1);
        scrollLayout.Controls.Add(viewport, 0, 1);
        left.Controls.Add(CreateGroup("Scrollbars and scrollable panel", scrollLayout));

        PictureBox picture = new()
        {
            Size = new Size(420, 220),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = rasterSample,
            TabStop = false
        };
        right.Controls.Add(CreateGroup("PictureBox", picture));
        return CreateTwoColumnPage("Additional controls", left, right);
    }

    private static Panel CreateScrollableSamplePanel() => new()
    {
        Size = new Size(280, 160),
        AutoScroll = true
    };

    private static Image LoadRasterSample()
    {
        using Stream stream = typeof(GalleryForm).Assembly.GetManifestResourceStream("Gubb.WinFormsReference.RasterA.png")
            ?? throw new InvalidOperationException("The shared raster sample image is missing.");
        using Image source = Image.FromStream(stream);
        return new Bitmap(source);
    }

    private static TabPage CreateTwoColumnPage(string title, Control left, Control right)
    {
        TableLayoutPanel columns = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(12)
        };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.Dock = DockStyle.Fill;
        right.Dock = DockStyle.Fill;
        columns.Controls.Add(left, 0, 0);
        columns.Controls.Add(right, 1, 0);
        return new TabPage(title) { Controls = { columns } };
    }

    private static FlowLayoutPanel NewColumn() => new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Padding = new Padding(4)
    };

    private static GroupBox CreateGroup(string title, params Control[] controls)
    {
        FlowLayoutPanel flow = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(10),
            Margin = new Padding(4, 4, 4, 12),
            Width = 460
        };
        flow.Controls.AddRange(controls);
        flow.Location = new Point(8, 24);
        return new GroupBox
        {
            Text = title,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 24, 8, 8),
            Width = 470,
            Controls = { flow }
        };
    }

    private static TableLayoutPanel Field(string labelText, Control editor)
    {
        TableLayoutPanel row = new()
        {
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Width = 420,
            Margin = new Padding(3, 4, 3, 4)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Label label = new() { Text = labelText, AutoSize = true, Anchor = AnchorStyles.Left };
        editor.Anchor = AnchorStyles.Left;
        row.Controls.Add(label, 0, 0);
        row.Controls.Add(editor, 1, 0);
        return row;
    }

    private static FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        FlowLayoutPanel row = new() { AutoSize = true, WrapContents = false, Margin = new Padding(3, 6, 3, 4) };
        row.Controls.AddRange(buttons);
        return row;
    }

    private static Button NewButton(string text) => new() { AutoSize = true, Text = text, UseVisualStyleBackColor = true, Margin = new Padding(3) };

    private static ComboBox NewComboBox(ComboBoxStyle style, params string[] values)
    {
        ComboBox combo = new() { DropDownStyle = style, Width = 280 };
        combo.Items.AddRange(values);
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
        return combo;
    }

    private void SelectPage(int index)
    {
        TabControl? tabs = Controls.Find("galleryTabs", true).OfType<TabControl>().FirstOrDefault();
        if (tabs is not null && index < tabs.TabPages.Count)
            tabs.SelectedIndex = index;
    }

    private void SetStatus(string message) => statusLabel.Text = message;

    private void WriteComparisonDetails()
    {
        OperatingSystem os = Environment.OSVersion;
        Console.WriteLine($"Gallery shown: requested color mode={Application.ColorMode}; effective dark={Application.IsDarkModeEnabled}; high contrast={SystemInformation.HighContrast}; OS={os}; DPI={DeviceDpi}; client={ClientSize}; controls={CountControls(this)}");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Console.WriteLine("Warning: WinForms dark mode requires Windows 11; platform-provided colours remain in use.");
        if (SystemInformation.HighContrast)
            Console.WriteLine("Warning: Windows high contrast is active; WinForms dark mode is unavailable and high-contrast colours remain in use.");
        Console.WriteLine($"System palette: Control={Hex(SystemColors.Control)} ControlText={Hex(SystemColors.ControlText)} Window={Hex(SystemColors.Window)} WindowText={Hex(SystemColors.WindowText)} GrayText={Hex(SystemColors.GrayText)} Highlight={Hex(SystemColors.Highlight)} HighlightText={Hex(SystemColors.HighlightText)} Menu={Hex(SystemColors.Menu)} MenuText={Hex(SystemColors.MenuText)}");
    }

    private static int CountControls(Control parent)
    {
        int count = 0;
        foreach (Control child in parent.Controls)
            count += 1 + CountControls(child);
        return count;
    }

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}

public sealed class GallerySettings
{
    public string Theme { get; set; } = "System";
    public string Renderer { get; set; } = "Vulkan";
    public bool Enabled { get; set; } = true;
    public int ScalePercent { get; set; } = 100;
}

public sealed class SampleRecord
{
    public string Name { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public bool Active { get; set; }
    public int Score { get; set; }
}
