using System.Buffers;
using System.Text.Json;

namespace CliReader.JsonExport;

internal sealed class NdjsonWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly ArrayBufferWriter<byte> _buffer = new(65536);
    private readonly Utf8JsonWriter _writer;

    public NdjsonWriter(Stream stream)
    {
        _stream = stream;
        _writer = new Utf8JsonWriter(_buffer, new JsonWriterOptions { SkipValidation = true });
    }

    public static NdjsonWriter Create(string path)
    {
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 262144);
        return new NdjsonWriter(stream);
    }

    public void Write(Action<Utf8JsonWriter> writeValue)
    {
        _buffer.Clear();
        _writer.Reset(_buffer);
        writeValue(_writer);
        _writer.Flush();
        _buffer.GetSpan(1)[0] = (byte)'\n';
        _buffer.Advance(1);
        _stream.Write(_buffer.WrittenSpan);
    }

    public void Dispose()
    {
        _writer.Dispose();
        _stream.Dispose();
    }
}
