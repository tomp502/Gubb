using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ColourControlTests
{
    [Test]
    public void ColourPickerConstructionRetainsRgbChannelsAndSliderConfiguration()
    {
        var initial = new RgbColor(18, 52, 86);
        var picker = new ColourPicker(initial);
        Slider[] sliders = Descendants(picker).OfType<Slider>().ToArray();
        Label[] labels = Descendants(picker).OfType<Label>().ToArray();

        Assert.That(picker.SelectedColour, Is.EqualTo(initial));
        Assert.That(sliders.Select(slider => (slider.Value, slider.Minimum, slider.Maximum, slider.SmallChange, slider.LargeChange)),
            Is.EqualTo([(18, 0, 255, 1, 16), (52, 0, 255, 1, 16), (86, 0, 255, 1, 16)]));
        Assert.That(labels.Select(label => label.Text), Does.Contain("18").And.Contain("52").And.Contain("86"));
        Assert.That(Descendants(picker).OfType<Rectangle>().Single().Colour, Is.EqualTo(initial));
        TextBox editor = picker.InternalChildren.OfType<TextBox>().Single();
        Assert.That(editor.Text, Is.EqualTo("#123456"));
        Assert.That(picker.InternalChildren.OfType<UiElement>().TakeLast(2), Is.EqualTo(new UiElement[]
        {
            Descendants(picker).OfType<Label>().Single(label => label.Text == "Hex colour (#RRGGBB)"),
            editor
        }));
    }

    [Test]
    public void ColourPickerEqualAssignmentIsSilentAndKeepsChannelSnapshot()
    {
        var colour = new RgbColor(1, 2, 3);
        var picker = new ColourPicker(colour);
        int notifications = 0;
        picker.SelectedColourChanged += (_, _) => notifications++;
        TextBox editor = picker.InternalChildren.OfType<TextBox>().Single();
        editor.Text = "#";

        picker.SelectedColour = colour;

        Assert.That(notifications, Is.Zero);
        Assert.That(picker.SelectedColour, Is.EqualTo(colour));
        Assert.That(Descendants(picker).OfType<Slider>().Select(slider => slider.Value), Is.EqualTo([1, 2, 3]));
        Assert.That(editor.Text, Is.EqualTo("#010203"));
    }

    [Test]
    public void ColourPickerHexDraftCommitsOnEnterAndEscapeRestoresCommittedColour()
    {
        var picker = new ColourPicker(new RgbColor(1, 2, 3));
        TextBox editor = picker.InternalChildren.OfType<TextBox>().Single();
        int notifications = 0;
        picker.SelectedColourChanged += (_, _) => notifications++;

        editor.Text = " #804020 ";
        Assert.That(picker.HandleFocusedKey(null!, editor, EditorKey.Enter, false, false, false, false, false, false), Is.True);

        Assert.That(picker.SelectedColour, Is.EqualTo(new RgbColor(128, 64, 32)));
        Assert.That(editor.Text, Is.EqualTo("#804020"));
        Assert.That(notifications, Is.EqualTo(1));

        editor.Text = "#80";
        Assert.That(picker.HandleFocusedKey(null!, editor, EditorKey.Enter, false, false, false, false, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("#80"), "Enter consumes an invalid draft without discarding it.");
        Assert.That(picker.HandleOwnedPartFocusLeaving(editor, ControlCoordinator.NumericFocusDisposition.Commit, null), Is.True);
        Assert.That(editor.Text, Is.EqualTo("#804020"), "Ordinary focus departure restores an invalid draft.");

        editor.Text = "#112233";
        Assert.That(picker.HandleOwnedPartFocusLeaving(editor, ControlCoordinator.NumericFocusDisposition.Preserve, null), Is.True);
        Assert.That(editor.Text, Is.EqualTo("#112233"), "Temporary focus suspension preserves the draft.");
        Assert.That(picker.HandleOwnedPartFocusLeaving(editor, ControlCoordinator.NumericFocusDisposition.Cancel, null), Is.True);
        Assert.That(editor.Text, Is.EqualTo("#804020"), "Cancellation restores the committed colour.");
        Assert.That(notifications, Is.EqualTo(1));

        editor.Text = "#a0b0c0";
        Assert.That(picker.HandleOwnedPartFocusLeaving(editor, ControlCoordinator.NumericFocusDisposition.Commit, null), Is.True);
        Assert.That(picker.SelectedColour, Is.EqualTo(new RgbColor(0xA0, 0xB0, 0xC0)));
        Assert.That(editor.Text, Is.EqualTo("#A0B0C0"));
        Assert.That(notifications, Is.EqualTo(2));

        editor.Text = "#FFFFFF";
        Assert.That(picker.HandleFocusedKey(null!, editor, EditorKey.Escape, false, false, false, false, false, false), Is.True);
        Assert.That(picker.SelectedColour, Is.EqualTo(new RgbColor(0xA0, 0xB0, 0xC0)));
        Assert.That(editor.Text, Is.EqualTo("#A0B0C0"));
        Assert.That(notifications, Is.EqualTo(2));
    }

    [Test]
    public void ColourPickerSynchronisesPartsBeforePublishingEventSnapshot()
    {
        var picker = new ColourPicker(new RgbColor(0, 0, 0));
        var next = new RgbColor(17, 34, 51);
        ColourPickerSelectedColourChangedEventArgs? observed = null;
        picker.SelectedColourChanged += (_, args) =>
        {
            Assert.That(picker.SelectedColour, Is.EqualTo(next));
            AssertColourParts(picker, next);
            observed = args;
        };

        picker.SelectedColour = next;

        Assert.That(observed!.OldColour, Is.EqualTo(new RgbColor(0, 0, 0)));
        Assert.That(observed.NewColour, Is.EqualTo(next));
        AssertColourParts(picker, next);
    }

    [Test]
    public void ColourPickerNewerReentrantAssignmentWinsAndSynchronisesEveryPart()
    {
        var picker = new ColourPicker(new RgbColor(0, 0, 0));
        var first = new RgbColor(10, 20, 30);
        var newer = new RgbColor(100, 120, 140);
        var events = new List<(RgbColor Old, RgbColor New)>();
        picker.SelectedColourChanged += (_, args) =>
        {
            events.Add((args.OldColour, args.NewColour));
            if (args.NewColour == first) picker.SelectedColour = newer;
        };

        picker.SelectedColour = first;

        Assert.That(picker.SelectedColour, Is.EqualTo(newer));
        Assert.That(events, Is.EqualTo([(new RgbColor(0, 0, 0), first), (first, newer)]));
        AssertColourParts(picker, newer);
    }

    [Test]
    public void ColourPickerChannelChangeUpdatesOnlyThatComponentInSelectedColour()
    {
        var picker = new ColourPicker(new RgbColor(10, 20, 30));
        Slider[] sliders = Descendants(picker).OfType<Slider>().ToArray();
        var changes = new List<ColourPickerSelectedColourChangedEventArgs>();
        picker.SelectedColourChanged += (_, args) => changes.Add(args);

        sliders[1].Value = 88;

        Assert.That(picker.SelectedColour, Is.EqualTo(new RgbColor(10, 88, 30)));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].OldColour, Is.EqualTo(new RgbColor(10, 20, 30)));
        Assert.That(changes[0].NewColour, Is.EqualTo(new RgbColor(10, 88, 30)));
        AssertColourParts(picker, new RgbColor(10, 88, 30));
    }

    [Test]
    public void ColourPicker_disposal_from_selected_colour_handler_stops_channel_notification()
    {
        var picker = new ColourPicker(new RgbColor(10, 20, 30));
        Slider[] sliders = Descendants(picker).OfType<Slider>().ToArray();
        Slider channel = sliders[1];
        var changes = new List<ColourPickerSelectedColourChangedEventArgs>();
        int channelNotifications = 0;
        picker.SelectedColourChanged += (_, args) =>
        {
            changes.Add(args);
            picker.Dispose();
        };
        channel.ValueChanged += (_, _) => channelNotifications++;

        Assert.DoesNotThrow(() => channel.Value = 88);

        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].OldColour, Is.EqualTo(new RgbColor(10, 20, 30)));
        Assert.That(changes[0].NewColour, Is.EqualTo(new RgbColor(10, 88, 30)));
        Assert.That(picker.IsDisposed, Is.True);
        Assert.That(sliders, Has.All.Property(nameof(Slider.IsDisposed)).True);
        Assert.That(channelNotifications, Is.Zero);
    }

    [Test]
    public void ColourPickerDisablingPropagatesToPrivateSlidersButKeepsAssignmentAvailable()
    {
        var picker = new ColourPicker(new RgbColor(1, 2, 3));
        picker.IsEnabled = false;
        Slider[] sliders = Descendants(picker).OfType<Slider>().ToArray();

        Assert.That(sliders.Select(slider => slider.IsEnabled), Is.EqualTo([false, false, false]));
        Assert.That(picker.InternalChildren.OfType<TextBox>().Single().IsEnabled, Is.False);
        picker.SelectedColour = new RgbColor(4, 5, 6);
        AssertColourParts(picker, new RgbColor(4, 5, 6));
    }

    [TestCase("#A1b2C3", 0xA1, 0xB2, 0xC3)]
    [TestCase("  #0000ff  ", 0, 0, 255)]
    public void ColourFieldRecognisesTrimmedSixDigitRgbPreview(string text, byte red, byte green, byte blue)
    {
        var field = new ColourField();
        field.Editor.Text = text;

        Assert.That(field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background), Is.True);
        Assert.That(background, Is.EqualTo(new RgbaColor(red, green, blue, 255)));
    }

    [TestCase("#abc")]
    [TestCase("#GG0000")]
    [TestCase("FF0000")]
    [TestCase("#12345678")]
    [TestCase("#12 456")]
    public void ColourFieldClearsPreviewForTextOutsideRgbGrammar(string text)
    {
        var field = new ColourField();
        field.Editor.Text = "#112233";
        Assert.That(field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? valid), Is.True);
        Assert.That(valid, Is.EqualTo(new RgbaColor(17, 34, 51, 255)));

        field.Editor.Text = text;

        Assert.That(field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? invalid), Is.True);
        Assert.That(invalid, Is.Null);
        Assert.That(field.Editor.Text, Is.EqualTo(text));
    }

    private static IEnumerable<UiElement> Descendants(UiElement root)
    {
        foreach (UiNode child in root.InternalChildren)
        {
            if (child is UiElement element)
            {
                yield return element;
                foreach (UiElement nested in Descendants(element)) yield return nested;
            }
        }
    }

    private static void AssertColourParts(ColourPicker picker, RgbColor expected)
    {
        Assert.That(Descendants(picker).OfType<Slider>().Select(slider => slider.Value),
            Is.EqualTo([expected.R, expected.G, expected.B]));
        Assert.That(Descendants(picker).OfType<Label>().Select(label => label.Text),
            Does.Contain(expected.R.ToString()).And.Contain(expected.G.ToString()).And.Contain(expected.B.ToString()));
        Assert.That(Descendants(picker).OfType<Rectangle>().Single().Colour, Is.EqualTo(expected));
        Assert.That(picker.InternalChildren.OfType<TextBox>().Single().Text,
            Is.EqualTo($"#{expected.R:X2}{expected.G:X2}{expected.B:X2}"));
    }
}
