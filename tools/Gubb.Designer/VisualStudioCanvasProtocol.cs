using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Gubb.Designer.CanvasProtocol;

[DataContract]
internal sealed class CanvasRequest
{
    [DataMember(Order = 1)] public long RequestId { get; set; }
    // Expected values include properties, CSS, structure and C# code-behind operations.
    [DataMember(Order = 2)] public string Operation { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string FormPath { get; set; } = string.Empty;
    [DataMember(Order = 4)] public string ProjectRoot { get; set; } = string.Empty;
    [DataMember(Order = 5)] public string Html { get; set; } = string.Empty;
    [DataMember(Order = 6)] public List<CanvasCssDraft> CssDrafts { get; set; } = new();
    // Canvas size is in logical DIPs; Scale maps DIPs to device pixels.
    [DataMember(Order = 7)] public double Width { get; set; }
    [DataMember(Order = 8)] public double Height { get; set; }
    [DataMember(Order = 9)] public double Scale { get; set; }
    [DataMember(Order = 10)] public long FrameId { get; set; }
    // Drop coordinates are in logical DIPs. ControlKind is label, button, textbox or container.
    [DataMember(Order = 11)] public double DropX { get; set; }
    [DataMember(Order = 12)] public double DropY { get; set; }
    [DataMember(Order = 13)] public string ControlKind { get; set; } = string.Empty;
    [DataMember(Order = 14)] public int? NodeIndex { get; set; }
    [DataMember(Order = 15)] public CanvasPropertyEdit? PropertyEdit { get; set; }
    [DataMember(Order = 16)] public int? InsertionOffset { get; set; }
    [DataMember(Order = 17)] public CanvasStructureEdit? StructureEdit { get; set; }
    [DataMember(Order = 18)] public CanvasSharedCssEdit? SharedCssEdit { get; set; }
    [DataMember(Order = 19)] public CanvasEventEdit? EventEdit { get; set; }
    [DataMember(Order = 20)] public DesignerProject? Project { get; set; }
}

[DataContract]
internal sealed class CanvasCssDraft
{
    [DataMember(Order = 1)] public string Path { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string Text { get; set; } = string.Empty;
    [DataMember(Order = 3)] public bool HasUtf8Bom { get; set; }
}

[DataContract]
internal sealed class CanvasResponse
{
    [DataMember(Order = 1)] public long RequestId { get; set; }
    [DataMember(Order = 2)] public bool Success { get; set; }
    [DataMember(Order = 3)] public string Error { get; set; } = string.Empty;
    [DataMember(Order = 4)] public long FrameId { get; set; }
    [DataMember(Order = 5)] public int PixelWidth { get; set; }
    [DataMember(Order = 6)] public int PixelHeight { get; set; }
    // Base64 for top-down raw BGRX32 bytes, matching WPF's Bgr32 pixel format.
    [DataMember(Order = 7)] public string PixelsBase64 { get; set; } = string.Empty;
    // Actual compiler-read paths, including imports, retained on partial failures.
    [DataMember(Order = 8)] public List<string> CssPaths { get; set; } = new();
    [DataMember(Order = 9)] public int? InsertionOffset { get; set; }
    [DataMember(Order = 10)] public string InsertionMarkup { get; set; } = string.Empty;
    [DataMember(Order = 11)] public CanvasDropHint? DropHint { get; set; }
    [DataMember(Order = 12)] public List<CanvasSourceControl> SourceControls { get; set; } = new();
    [DataMember(Order = 13)] public int? SelectedNodeIndex { get; set; }
    [DataMember(Order = 14)] public CanvasControlProperties? Properties { get; set; }
    [DataMember(Order = 15)] public CanvasSourceReplacement? Replacement { get; set; }
    [DataMember(Order = 16)] public int? SelectionOffset { get; set; }
    [DataMember(Order = 17)] public CanvasCssReplacement? CssReplacement { get; set; }
    [DataMember(Order = 18)] public CanvasCodeModel? CodeModel { get; set; }
    [DataMember(Order = 19)] public bool NoChange { get; set; }
}

[DataContract]
internal sealed class CanvasStructureEdit
{
    [DataMember(Order = 1)] public string Kind { get; set; } = string.Empty;
    // Resize changes are logical DIPs; move uses CanvasRequest.DropX and DropY.
    [DataMember(Order = 2)] public double ChangeWidth { get; set; }
    [DataMember(Order = 3)] public double ChangeHeight { get; set; }
}

[DataContract]
internal sealed class CanvasControlProperties
{
    [DataMember(Order = 1)] public int NodeIndex { get; set; }
    [DataMember(Order = 2)] public string ControlType { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string Id { get; set; } = string.Empty;
    [DataMember(Order = 4)] public string Classes { get; set; } = string.Empty;
    [DataMember(Order = 5)] public string Width { get; set; } = string.Empty;
    [DataMember(Order = 6)] public string Height { get; set; } = string.Empty;
    [DataMember(Order = 7)] public string? Text { get; set; }
    [DataMember(Order = 8)] public string Colour { get; set; } = string.Empty;
    [DataMember(Order = 9)] public double MeasuredWidth { get; set; }
    [DataMember(Order = 10)] public double MeasuredHeight { get; set; }
    [DataMember(Order = 11)] public bool CanEditIdentitySize { get; set; }
    [DataMember(Order = 12)] public bool CanEditColour { get; set; }
    [DataMember(Order = 13)] public string EditRestriction { get; set; } = string.Empty;
    [DataMember(Order = 14)] public List<CanvasPropertyOrigin> Origins { get; set; } = new();
    [DataMember(Order = 15)] public bool HasMeasuredPlacement { get; set; }
    [DataMember(Order = 16)] public List<CanvasAuthoredEvent> Events { get; set; } = new();
}

[DataContract]
internal sealed class CanvasPropertyOrigin
{
    [DataMember(Order = 1)] public string Property { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string Origin { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string Path { get; set; } = string.Empty;
    [DataMember(Order = 4)] public string Selector { get; set; } = string.Empty;
    [DataMember(Order = 5)] public int RuleIndex { get; set; } = -1;
    [DataMember(Order = 6)] public int DeclarationIndex { get; set; } = -1;
    [DataMember(Order = 7)] public int Line { get; set; }
    [DataMember(Order = 8)] public int Column { get; set; }
    [DataMember(Order = 9)] public string Value { get; set; } = string.Empty;
    [DataMember(Order = 10)] public bool Editable { get; set; }
    [DataMember(Order = 11)] public string Reason { get; set; } = string.Empty;
    [DataMember(Order = 12)] public bool Important { get; set; }
}

[DataContract]
internal sealed class CanvasSharedCssEdit
{
    [DataMember(Order = 1)] public string Property { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string Value { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string Path { get; set; } = string.Empty;
    [DataMember(Order = 4)] public int RuleIndex { get; set; }
    [DataMember(Order = 5)] public int DeclarationIndex { get; set; }
}

[DataContract]
internal sealed class CanvasCssReplacement
{
    [DataMember(Order = 1)] public string Path { get; set; } = string.Empty;
    [DataMember(Order = 2)] public int Offset { get; set; }
    [DataMember(Order = 3)] public int Length { get; set; }
    [DataMember(Order = 4)] public string Text { get; set; } = string.Empty;
}

[DataContract]
internal sealed class CanvasEventEdit
{
    [DataMember(Order = 1)] public string EventName { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string HandlerKey { get; set; } = string.Empty;
}

[DataContract]
internal sealed class CanvasAuthoredEvent
{
    [DataMember(Order = 1)] public string EventName { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string HandlerKey { get; set; } = string.Empty;
    [DataMember(Order = 3)] public bool IsSupported { get; set; }
    [DataMember(Order = 4)] public string UnsupportedReason { get; set; } = string.Empty;
}

[DataContract]
internal sealed class CanvasCodeModel
{
    [DataMember(Order = 1)] public List<CanvasCodeNode> Nodes { get; set; } = new();
    [DataMember(Order = 2)] public List<string> HandlerKeys { get; set; } = new();
}

[DataContract]
internal sealed class CanvasCodeNode
{
    [DataMember(Order = 1)] public int NodeIndex { get; set; }
    [DataMember(Order = 2)] public string Id { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string ElementType { get; set; } = string.Empty;
    [DataMember(Order = 4)] public bool IsAddressable { get; set; }
    [DataMember(Order = 5)] public string UnsupportedReason { get; set; } = string.Empty;
    [DataMember(Order = 6)] public List<string> HandlerKeys { get; set; } = new();
}

[DataContract]
internal sealed class CanvasPropertyEdit
{
    [DataMember(Order = 1)] public string Group { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string Id { get; set; } = string.Empty;
    [DataMember(Order = 3)] public string Classes { get; set; } = string.Empty;
    [DataMember(Order = 4)] public string Width { get; set; } = string.Empty;
    [DataMember(Order = 5)] public string Height { get; set; } = string.Empty;
    [DataMember(Order = 6)] public string Text { get; set; } = string.Empty;
    [DataMember(Order = 7)] public string Colour { get; set; } = string.Empty;
    [DataMember(Order = 8)] public bool ConfirmIdChange { get; set; }
}

[DataContract]
internal sealed class CanvasSourceReplacement
{
    [DataMember(Order = 1)] public int Offset { get; set; }
    [DataMember(Order = 2)] public int Length { get; set; }
    [DataMember(Order = 3)] public string Text { get; set; } = string.Empty;
}

[DataContract]
internal sealed class CanvasSourceControl
{
    [DataMember(Order = 1)] public int NodeIndex { get; set; }
    [DataMember(Order = 2)] public int StartOffset { get; set; }
    [DataMember(Order = 3)] public int EndOffset { get; set; }
    [DataMember(Order = 4)] public double X { get; set; }
    [DataMember(Order = 5)] public double Y { get; set; }
    [DataMember(Order = 6)] public double Width { get; set; }
    [DataMember(Order = 7)] public double Height { get; set; }
    [DataMember(Order = 8)] public int? ParentNodeIndex { get; set; }
    [DataMember(Order = 9)] public string Caption { get; set; } = string.Empty;
    [DataMember(Order = 10)] public string ExpansionKey { get; set; } = string.Empty;
    [DataMember(Order = 11)] public bool HasPlacement { get; set; }
}

[DataContract]
internal sealed class CanvasDropHint
{
    [DataMember(Order = 1)] public double X { get; set; }
    [DataMember(Order = 2)] public double Y { get; set; }
    [DataMember(Order = 3)] public double Width { get; set; }
    [DataMember(Order = 4)] public double Height { get; set; }
    // "line" marks insertion beside a sibling; "container" marks an append target.
    [DataMember(Order = 5)] public string Kind { get; set; } = string.Empty;
}

internal static class CanvasWire
{
    internal const int MaximumFrameLength = 64 * 1024 * 1024;
    private const int LengthPrefixSize = sizeof(int);

    internal static T? Read<T>(Stream stream) where T : class
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var lengthPrefix = new byte[LengthPrefixSize];
        try
        {
            lengthPrefix[0] = reader.ReadByte();
        }
        catch (EndOfStreamException)
        {
            return null;
        }

        ReadExactly(reader, lengthPrefix, 1, LengthPrefixSize - 1);
        uint frameLength = (uint)lengthPrefix[0] |
            ((uint)lengthPrefix[1] << 8) |
            ((uint)lengthPrefix[2] << 16) |
            ((uint)lengthPrefix[3] << 24);
        if (frameLength == 0 || frameLength > MaximumFrameLength)
        {
            throw new InvalidDataException("The canvas protocol frame length is outside the supported range.");
        }

        var payload = new byte[(int)frameLength];
        ReadExactly(reader, payload, 0, payload.Length);
        using var payloadStream = new MemoryStream(payload, writable: false);
        var serializer = new DataContractJsonSerializer(typeof(T));
        object? value = serializer.ReadObject(payloadStream);
        if (value is not T result)
        {
            throw new InvalidDataException("The canvas protocol frame did not contain the expected DTO.");
        }

        return result;
    }

    internal static void Write<T>(Stream stream, T value) where T : class
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var serializer = new DataContractJsonSerializer(typeof(T));
        using var payloadStream = new MemoryStream();
        serializer.WriteObject(payloadStream, value);
        if (payloadStream.Length <= 0 || payloadStream.Length > MaximumFrameLength)
        {
            throw new InvalidDataException("The canvas protocol frame length is outside the supported range.");
        }

        byte[] payload = payloadStream.ToArray();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(payload.Length);
        writer.Write(payload);
        writer.Flush();
    }

    private static void ReadExactly(BinaryReader reader, byte[] buffer, int offset, int count)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = reader.Read(buffer, offset + totalRead, count - totalRead);
            if (read == 0)
            {
                throw new EndOfStreamException("The canvas protocol frame ended before its declared length.");
            }

            totalRead += read;
        }
    }
}
