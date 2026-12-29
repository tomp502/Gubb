using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledUiCodecTests
{
    // Schema 8, one generic root, no records after it. These bytes are written
    // independently of CompiledUiCodec.Write and document the current offsets.
    private static readonly byte[] Minimal =
    [
        0x47, 0x55, 0x42, 0x42, 0x08, 0x00, 0x00, 0x00, // magic, version, flags
        0x01, 0x00, 0x00, 0x00,                         // string count
        0x07, 0x00, 0x00, 0x00,                         // string byte length
        0x65, 0x6c, 0x65, 0x6d, 0x65, 0x6e, 0x74,       // "element"
        0x01, 0x00, 0x00, 0x00,                         // node count
        0x00, 0x00, 0x00, 0x00,                         // root index
        0x00, 0x00, 0x00, 0x00,                         // kind string index
        0xff, 0xff, 0xff, 0xff,                         // absent id
        0xff, 0xff, 0xff, 0xff,                         // absent tag
        0x00,                                           // not an instance boundary
        0x00, 0x00, 0x00, 0x00,                         // class count
        0x00, 0x00, 0x00, 0x00,                         // property count
        0x00, 0x00, 0x00, 0x00,                         // inline style count
        0x00, 0x00, 0x00, 0x00,                         // content count
        0x00, 0x00, 0x00, 0x00,                         // event count
        0x00, 0x00, 0x00, 0x00,                         // rule count
        0x00, 0x00, 0x00, 0x00                          // source-map count
    ];

    // Schema 8 with one node and five properties. Property values begin at
    // byte 100: Boolean, Number, RGB, nullable RGB, then Percentage length.
    // This literal is deliberately independent of CompiledUiCodec.Write.
    private static readonly byte[] TypedPayload =
    [
        0x47,0x55,0x42,0x42,0x08,0x00,0x00,0x00, 0x06,0x00,0x00,0x00,
        0x07,0x00,0x00,0x00,0x65,0x6c,0x65,0x6d,0x65,0x6e,0x74,
        0x04,0x00,0x00,0x00,0x62,0x6f,0x6f,0x6c,
        0x03,0x00,0x00,0x00,0x6e,0x75,0x6d,
        0x03,0x00,0x00,0x00,0x72,0x67,0x62,
        0x08,0x00,0x00,0x00,0x6e,0x75,0x6c,0x6c,0x61,0x62,0x6c,0x65,
        0x06,0x00,0x00,0x00,0x6c,0x65,0x6e,0x67,0x74,0x68,
        0x01,0x00,0x00,0x00, 0x00,0x00,0x00,0x00,
        0x00,0x00,0x00,0x00, 0xff,0xff,0xff,0xff, 0xff,0xff,0xff,0xff, 0x00,
        0x00,0x00,0x00,0x00, 0x05,0x00,0x00,0x00,
        0x01,0x00,0x00,0x00,0x00,
        0x02,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0xf8,0x3f,
        0x03,0x00,0x00,0x00,0x0c,0x22,0x38,
        0x04,0x00,0x00,0x00,0x01,0x01,0x02,0x03,
        0x05,0x00,0x00,0x00,0x02,0x00,0x00,0x00,0x00,0x00,0xc0,0x42,0x40,
        0x00,0x00,0x00,0x00, 0x00,0x00,0x00,0x00, 0x00,0x00,0x00,0x00,
        0x00,0x00,0x00,0x00, 0x00,0x00,0x00,0x00
    ];

    private static readonly CompiledUiDescription MinimalModel = new([new CompiledNodeDefinition("element")]);

    [Test]
    public void Minimal_schema8_fixture_reads_and_writes_independently()
    {
        var expected = MinimalModel;
        var read = CompiledUiCodec.Read(new MemoryStream(Minimal));
        AssertDescription(expected, read);

        using var output = new MemoryStream();
        CompiledUiCodec.Write(output, expected);
        Assert.That(output.ToArray(), Is.EqualTo(Minimal));
        AssertDescription(expected, CompiledUiCodec.Read(new MemoryStream(output.ToArray())));
    }

    [Test]
    public void A_panel_cannot_request_both_a_fixed_card_and_a_selector()
    {
        var tree = new CompiledUiDescription([
            new("element", "root", "div", content: [CompiledContent.Child(1)]),
            new("element", "feed", "div", properties: [
                new("card-selector", CompiledValue.From(true)),
                new("card-resource", CompiledValue.From("Line.gubb"))])
        ], []);
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, tree))!;
        Assert.That(error.Message, Does.Contain("repeat"));
    }

    [Test]
    public void Runtime_skips_framed_binding_data_and_rejects_a_false_length()
    {
        byte[] card = [.. Minimal, 2, 0, 0, 0, 0xff, 0xfe];
        card[6] = 1;
        CompiledUiDescription view = CompiledUiCodec.Read(new MemoryStream(card));
        using var output = new MemoryStream();
        CompiledUiCodec.Write(output, view);
        Assert.That(output.ToArray(), Is.EqualTo(Minimal));

        card[Minimal.Length] = 3;
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(card)));
        card[Minimal.Length] = 1;
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(card)));
    }

    [Test]
    public void Reader_refuses_schema3()
    {
        var previousSchema = (byte[])Minimal.Clone();
        previousSchema[4] = 3;
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(previousSchema)));
        Assert.That(error!.Message, Is.EqualTo("Unsupported Gubb compiled UI schema version; recompile the UI source."));
    }

    [Test]
    public void Rich_description_round_trips_semantics_and_selector_parts()
    {
        var source = RichDescription();
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, source);
        stream.Position = 0;
        AssertDescription(source, CompiledUiCodec.Read(stream));
    }

    [Test]
    public void Empty_source_map_canonicalises_to_absent_and_streams_remain_open()
    {
        var stream = new TrackingStream(Minimal);
        var result = CompiledUiCodec.Read(stream);
        Assert.That(result.SourceMap, Is.Null);
        Assert.That(stream.WasDisposed, Is.False);

        var explicitEmptyMap = new CompiledUiDescription([new CompiledNodeDefinition("element")], sourceMap: new CompiledSourceMap([]));
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, explicitEmptyMap);
        encoded.Position = 0;
        Assert.That(CompiledUiCodec.Read(encoded).SourceMap, Is.Null);

        var destination = new TrackingWriteStream();
        destination.Write([0xaa, 0xbb, 0xcc]); destination.Position = 2;
        CompiledUiCodec.Write(destination, MinimalModel);
        Assert.That(destination.WasDisposed, Is.False);
        Assert.That(destination.CanWrite, Is.True);
        Assert.That(destination.ToArray()[..2], Is.EqualTo(new byte[] { 0xaa, 0xbb }));
        Assert.That(destination.ToArray()[2..], Is.EqualTo(Minimal));
    }

    [TestCase(0)]  // before the magic
    [TestCase(4)]  // midway through the header
    [TestCase(6)]  // midway through the flags
    [TestCase(7)]  // last header byte omitted
    [TestCase(23)] // midway through the node count
    [TestCase(71)] // final source-map count omitted
    public void Truncated_minimal_records_are_rejected(int length)
    {
        Assert.Throws<EndOfStreamException>(() => CompiledUiCodec.Read(new MemoryStream(Minimal[..length])));
    }

    [TestCase(0, "The file is not a Gubb compiled UI.")] // bad magic
    [TestCase(6, "Unsupported compiled UI header flags.")] // unsupported flags
    [TestCase(72, "Trailing bytes follow the compiled UI records.")] // trailing byte
    public void Header_and_trailing_data_are_rejected(int mutation, string expectedMessage)
    {
        var bytes = (byte[])Minimal.Clone();
        if (mutation == 0) bytes[0] = 0;
        else if (mutation == 6) bytes[6] = 2;
        else bytes = [.. bytes, 0];
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes)));
        Assert.That(error!.Message, Is.EqualTo(expectedMessage));
    }

    [TestCase(16)]
    [TestCase(27)]
    [TestCase(43)]
    public void Invalid_utf8_root_index_and_boundary_marker_are_rejected(int offset)
    {
        var bytes = (byte[])Minimal.Clone();
        bytes[offset] = offset switch { 16 => 0xff, 27 => 1, _ => 2 };
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes)));
        Assert.That(error!.Message, Is.EqualTo(offset switch
        {
            16 => "The compiled UI contains invalid UTF-8.",
            27 => "The compiled UI root index is invalid.",
            _ => "Invalid instance-boundary marker."
        }));
    }

    [TestCase(8, 0xff, 0xff, 0xff, 0x7f)]
    [TestCase(12, 0xff, 0xff, 0xff, 0xff)]
    [TestCase(12, 0x01, 0x00, 0x10, 0x00)]
    public void Invalid_string_counts_and_lengths_are_rejected(int offset, byte b0, byte b1, byte b2, byte b3)
    {
        var bytes = (byte[])Minimal.Clone();
        bytes[offset] = b0; bytes[offset + 1] = b1; bytes[offset + 2] = b2; bytes[offset + 3] = b3;
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes)));
    }

    [Test]
    public void Duplicate_string_table_entries_are_rejected()
    {
        var bytes = (byte[])Minimal.Clone();
        bytes[8] = 2; // two strings
        var duplicate = new byte[bytes.Length + 11];
        Array.Copy(bytes, 0, duplicate, 0, 23);
        duplicate[23] = 7; // little-endian byte length 7
        Array.Copy(bytes, 16, duplicate, 27, 7);
        Array.Copy(bytes, 23, duplicate, 34, bytes.Length - 23);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(duplicate)));
    }

    [Test]
    public void Independent_typed_payload_fixture_reads_expected_values_and_boolean_forms()
    {
        var registry = TypedRegistry();
        var expected = new CompiledUiDescription([new CompiledNodeDefinition("element", properties:
        [
            new("bool", CompiledValue.From(false)), new("num", CompiledValue.From(1.5)),
            new("rgb", CompiledValue.From(new RgbColor(12, 34, 56))),
            new("nullable", CompiledValue.From((RgbColor?)new RgbColor(1, 2, 3))),
            new("length", CompiledValue.From(LayoutLength.Percentage(37.5)))
        ])]);
        var actual = CompiledUiCodec.Read(new MemoryStream(TypedPayload), registry);
        AssertDescription(expected, actual);
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, expected, registry);
        Assert.That(encoded.ToArray(), Is.EqualTo(TypedPayload));

        var trueBoolean = (byte[])TypedPayload.Clone(); trueBoolean[100] = 1;
        var trueExpected = new CompiledUiDescription([new CompiledNodeDefinition("element", properties:
        [
            new("bool", CompiledValue.From(true)), .. expected.Nodes[0].Properties.Skip(1)
        ])]);
        AssertDescription(trueExpected, CompiledUiCodec.Read(new MemoryStream(trueBoolean), registry));
    }

    [Test]
    public void Independent_typed_payload_fixture_rejects_nonfinite_number()
    {
        var bytes = (byte[])TypedPayload.Clone();
        // Number payload at bytes 105–112: little-endian IEEE 754 quiet NaN.
        byte[] quietNaN = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xf8, 0x7f];
        Array.Copy(quietNaN, 0, bytes, 105, quietNaN.Length);

        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes), TypedRegistry()));
        Assert.That(error!.Message, Is.EqualTo("A compiled value payload does not match its declared type."));
    }

    [TestCase(100, 2)] // Boolean marker
    [TestCase(124, 2)] // nullable-colour marker
    [TestCase(132, 255)] // unknown layout-length marker
    public void Independent_typed_payload_fixture_rejects_invalid_markers(int offset, byte value)
    {
        var bytes = (byte[])TypedPayload.Clone(); bytes[offset] = value;
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes), TypedRegistry()));
        Assert.That(error!.Message, Is.EqualTo(offset switch
        {
            100 => "Invalid Boolean value.",
            124 => "Invalid nullable color marker.",
            _ => "Invalid layout length marker."
        }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Independent_typed_payload_fixture_rejects_negative_and_nonfinite_lengths(bool nonfinite)
    {
        var bytes = (byte[])TypedPayload.Clone();
        if (nonfinite) { bytes[139] = 0xf0; bytes[140] = 0x7f; }
        else bytes[140] = 0xc0;
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Read(new MemoryStream(bytes), TypedRegistry()));
        Assert.That(error!.Message, Is.EqualTo("A layout length must be finite and non-negative."));
    }

    [Test]
    public void Reader_starts_at_current_position_and_accepts_short_reads()
    {
        using var stream = new ShortReadStream([0xaa, .. Minimal]);
        stream.Position = 1;
        AssertDescription(MinimalModel, CompiledUiCodec.Read(stream));
    }

    [Test]
    public void Reader_accepts_nonseekable_stream()
    {
        using var stream = new NonSeekableReadStream(Minimal);
        AssertDescription(MinimalModel, CompiledUiCodec.Read(stream));
    }

    [Test]
    public void Null_and_incapable_streams_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => CompiledUiCodec.Read(null!));
        Assert.Throws<ArgumentNullException>(() => CompiledUiCodec.Write(null!, MinimalModel));
        Assert.Throws<ArgumentNullException>(() => CompiledUiCodec.Write(new MemoryStream(), null!));
        Assert.Throws<ArgumentException>(() => CompiledUiCodec.Read(new WriteOnlyStream()));
        Assert.Throws<ArgumentException>(() => CompiledUiCodec.Write(new ReadOnlyStream(), MinimalModel));
    }

    [Test]
    public void Write_rejects_bad_tree_and_invalid_registered_values()
    {
        var registry = TestRegistry();
        var badValue = new CompiledUiDescription([new CompiledNodeDefinition("element", properties:
            [new CompiledPropertyValue("flag", new CompiledValue(CompiledValueKind.Boolean, "not bool"))])]);
        var outOfRange = new CompiledUiDescription([new CompiledNodeDefinition("element", content: [CompiledContent.Child(4)])]);
        var cycle = new CompiledUiDescription([new CompiledNodeDefinition("element", content: [CompiledContent.Child(0)])]);
        var orphan = new CompiledUiDescription([new CompiledNodeDefinition("element"), new CompiledNodeDefinition("element")]);
        var sharedChild = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(3)]),
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(3)]),
            new CompiledNodeDefinition("element")
        ]);

        Assert.Throws<InvalidDataException>(() => Write(badValue, registry));
        Assert.Throws<InvalidDataException>(() => Write(outOfRange, registry));
        Assert.Throws<InvalidDataException>(() => Write(cycle, registry));
        Assert.Throws<InvalidDataException>(() => Write(orphan, registry));
        Assert.Throws<InvalidDataException>(() => Write(sharedChild, registry));
    }

    [Test]
    public void Write_rejects_nonfinite_number_property()
    {
        var description = new CompiledUiDescription([new CompiledNodeDefinition("element", properties:
            [new CompiledPropertyValue("num", CompiledValue.From(double.NaN))])]);

        Assert.Throws<InvalidDataException>(() => Write(description, TypedRegistry()));
    }

    [Test]
    public void Write_rejects_duplicate_ids_invalid_source_maps_and_oversized_strings()
    {
        var duplicateIds = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", "shared", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", "shared")
        ]);
        var invalidSourceMap = new CompiledUiDescription([new CompiledNodeDefinition("element")], sourceMap:
            new CompiledSourceMap([new CompiledSourceLocation(CompiledSourceRecordKind.Node, 4, 0, "ui.gubb", 1, 1)]));
        var invalidSourceKind = new CompiledUiDescription([new CompiledNodeDefinition("element")], sourceMap:
            new CompiledSourceMap([new CompiledSourceLocation((CompiledSourceRecordKind)99, 0, 0, "ui.gubb", 1, 1)]));
        var oversized = new CompiledUiDescription([new CompiledNodeDefinition("element", content:
            [CompiledContent.TextRun(new string('x', 1_048_577))])]);

        Assert.Throws<InvalidDataException>(() => Write(duplicateIds, TestRegistry()));
        Assert.Throws<InvalidDataException>(() => Write(invalidSourceMap, TestRegistry()));
        Assert.Throws<InvalidDataException>(() => Write(invalidSourceKind, TestRegistry()));
        Assert.Throws<InvalidDataException>(() => Write(oversized, TestRegistry()));
    }

    [Test]
    public void Write_accepts_depth_256_and_rejects_depth_257()
    {
        var atLimit = Chain(256);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, atLimit);
        stream.Position = 0;
        AssertDescription(atLimit, CompiledUiCodec.Read(stream));
        Assert.Throws<InvalidDataException>(() => Write(Chain(257), TestRegistry()));
    }

    [Test]
    public void Write_round_trips_all_value_kinds_and_layout_length_forms()
    {
        var registry = TestRegistry();
        var values = new[]
        {
            CompiledValue.From(""), CompiledValue.From("café"), CompiledValue.From("café"),
            CompiledValue.From(false), CompiledValue.From(true), CompiledValue.From(0d),
            CompiledValue.From(-2.25d), CompiledValue.From(new RgbColor(12, 34, 56)),
            CompiledValue.From((RgbColor?)null), CompiledValue.From((RgbColor?)new RgbColor(1, 2, 3)),
            CompiledValue.From(LayoutLength.Auto), CompiledValue.From(LayoutLength.Pixels(0)),
            CompiledValue.From(LayoutLength.Pixels(1.5)), CompiledValue.From(LayoutLength.Percentage(0)),
            CompiledValue.From(LayoutLength.Percentage(37.5)), CompiledValue.From(LayoutLength.MinContent),
            CompiledValue.From(LayoutLength.MaxContent), CompiledValue.From(LayoutLength.None)
        };
        var nodes = new List<CompiledNodeDefinition>();
        for (var index = 0; index < values.Length; index++)
            nodes.Add(new CompiledNodeDefinition("element", content: index + 1 < values.Length ? [CompiledContent.Child(index + 1)] : [],
                properties: [new CompiledPropertyValue($"p{index}", values[index])]));
        var description = new CompiledUiDescription(nodes);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description, registry);
        stream.Position = 0;
        AssertDescription(description, CompiledUiCodec.Read(stream, registry));
    }

    private static CompiledUiRegistry TestRegistry()
    {
        var registry = new CompiledUiRegistry().RegisterKind<UiElement>("element", static () => throw new AssertionException("Codec invoked a factory."));
        var kinds = new[] { CompiledValueKind.String, CompiledValueKind.String, CompiledValueKind.String,
            CompiledValueKind.Boolean, CompiledValueKind.Boolean, CompiledValueKind.Number, CompiledValueKind.Number,
            CompiledValueKind.RgbColor, CompiledValueKind.NullableRgbColor, CompiledValueKind.NullableRgbColor,
            CompiledValueKind.LayoutLength, CompiledValueKind.LayoutLength, CompiledValueKind.LayoutLength,
            CompiledValueKind.LayoutLength, CompiledValueKind.LayoutLength, CompiledValueKind.LayoutLength,
            CompiledValueKind.LayoutLength, CompiledValueKind.LayoutLength };
        for (var i = 0; i < kinds.Length; i++) registry.RegisterProperty("element", $"p{i}", kinds[i], static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterProperty("element", "flag", CompiledValueKind.Boolean, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterStyleProperty("width", LayoutProperties.Width, CompiledValueKind.LayoutLength, static value => (LayoutLength)value.Value!);
        return registry;
    }

    private static CompiledUiRegistry TypedRegistry()
    {
        var registry = new CompiledUiRegistry().RegisterKind<UiElement>("element", static () => throw new AssertionException("Codec invoked a factory."));
        registry.RegisterProperty("element", "bool", CompiledValueKind.Boolean, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterProperty("element", "num", CompiledValueKind.Number, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterProperty("element", "rgb", CompiledValueKind.RgbColor, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterProperty("element", "nullable", CompiledValueKind.NullableRgbColor, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        registry.RegisterProperty("element", "length", CompiledValueKind.LayoutLength, static (_, _) => throw new AssertionException("Codec invoked a setter."));
        return registry;
    }

    private static void Write(CompiledUiDescription description, CompiledUiRegistry registry) => CompiledUiCodec.Write(new MemoryStream(), description, registry);

    private static CompiledUiDescription Chain(int depth)
    {
        var nodes = Enumerable.Range(0, depth + 1)
            .Select(index => new CompiledNodeDefinition("element", content: index < depth ? [CompiledContent.Child(index + 1)] : []))
            .ToArray();
        return new CompiledUiDescription(nodes);
    }

    private static CompiledUiDescription RichDescription()
    {
        var inline = new[]
        {
            new CompiledStyleValue("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Percentage(50)), true),
            new CompiledStyleValue("color", StyleKeyword.Value, CompiledValue.From((RgbaColor?)new RgbaColor(4, 5, 6, 255))),
            new CompiledStyleValue("display", StyleKeyword.Inherit, default),
            new CompiledStyleValue("font-size", StyleKeyword.Initial, default),
            new CompiledStyleValue("gap", StyleKeyword.Unset, default)
        };
        var rules = new[]
        {
            new CompiledStyleRule(Selector.Parse("panel.card > label#title, .card :focus-visible"),
                [new CompiledStyleValue("font-size", StyleKeyword.Value, CompiledValue.From(13.5))], "panel.card > label#title, .card :focus-visible")
        };
        var nodes = new[]
        {
            new CompiledNodeDefinition("element", "same", "panel", ["card", "surface"], inlineStyle: inline,
                content: [CompiledContent.Child(3)], isInstanceBoundary: true),
            new CompiledNodeDefinition("element", "root", "shell", ["app"], content:
                [CompiledContent.TextRun("before"), CompiledContent.Child(0), CompiledContent.TextRun("after"), CompiledContent.Child(2), CompiledContent.Child(4)]),
            new CompiledNodeDefinition("label", "title", "label", ["caption"],
                properties: [new CompiledPropertyValue("font-family", CompiledValue.From("café"))],
                content: [CompiledContent.TextRun("Latin café"), CompiledContent.TextRun(" again")],
                events: []),
            new CompiledNodeDefinition("element", "same", "section", ["inner"], isInstanceBoundary: true),
            new CompiledNodeDefinition("button", "action", "button", ["primary"],
                events: [new CompiledEventBinding("Click", "activate")])
        };
        var map = new CompiledSourceMap([
            new(CompiledSourceRecordKind.Node, 0, 0, "ui.gubb", 1, 1),
            new(CompiledSourceRecordKind.Rule, 0, 0, "ui.gubb", 3, 1),
            new(CompiledSourceRecordKind.InlineDeclaration, 0, 0, "ui.gubb", 2, 3),
            new(CompiledSourceRecordKind.RuleDeclaration, 0, 0, "ui.gubb", 4, 5),
            new(CompiledSourceRecordKind.EventBinding, 4, 0, "ui.gubb", 5, 2)
        ]);
        return new CompiledUiDescription(nodes, rules, 1, map);
    }

    private static void AssertDescription(CompiledUiDescription expected, CompiledUiDescription actual)
    {
        Assert.That(actual.RootNodeIndex, Is.EqualTo(expected.RootNodeIndex));
        Assert.That(actual.Nodes.Count, Is.EqualTo(expected.Nodes.Count));
        for (var i = 0; i < expected.Nodes.Count; i++)
        {
            var e = expected.Nodes[i]; var a = actual.Nodes[i];
            Assert.That(a.Kind, Is.EqualTo(e.Kind)); Assert.That(a.Id, Is.EqualTo(e.Id)); Assert.That(a.Tag, Is.EqualTo(e.Tag));
            Assert.That(a.IsInstanceBoundary, Is.EqualTo(e.IsInstanceBoundary));
            Assert.That(a.Classes, Is.EqualTo(e.Classes)); Assert.That(a.Properties, Is.EqualTo(e.Properties));
            Assert.That(a.InlineStyle, Is.EqualTo(e.InlineStyle)); Assert.That(a.Content, Is.EqualTo(e.Content)); Assert.That(a.Events, Is.EqualTo(e.Events));
        }
        Assert.That(actual.Rules.Count, Is.EqualTo(expected.Rules.Count));
        for (var i = 0; i < expected.Rules.Count; i++)
        {
            var expectedParts = expected.Rules[i].Selector.ExportCompiledParts();
            var actualParts = actual.Rules[i].Selector.ExportCompiledParts();
            Assert.That(actual.Rules[i].DiagnosticSelectorText, Is.EqualTo(expected.Rules[i].DiagnosticSelectorText));
            Assert.That(actualParts.Count, Is.EqualTo(expectedParts.Count));
            for (var b = 0; b < expectedParts.Count; b++)
            {
                Assert.That(actualParts[b].Count, Is.EqualTo(expectedParts[b].Count));
                for (var p = 0; p < expectedParts[b].Count; p++)
                {
                    Assert.That(actualParts[b][p].RelationToPrevious, Is.EqualTo(expectedParts[b][p].RelationToPrevious));
                    Assert.That(actualParts[b][p].Tests, Is.EqualTo(expectedParts[b][p].Tests));
                }
            }
            Assert.That(actual.Rules[i].Declarations, Is.EqualTo(expected.Rules[i].Declarations));
        }
        Assert.That(actual.SourceMap?.Locations, Is.EqualTo(expected.SourceMap?.Locations));
    }

    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing) { WasDisposed = true; base.Dispose(disposing); }
    }
    private sealed class TrackingWriteStream : MemoryStream
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing) { WasDisposed = true; base.Dispose(disposing); }
    }
    private sealed class ShortReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 3)]);
    }
    private sealed class NonSeekableReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
    private sealed class WriteOnlyStream : MemoryStream { public override bool CanRead => false; }
    private sealed class ReadOnlyStream : MemoryStream { public override bool CanWrite => false; }
}
