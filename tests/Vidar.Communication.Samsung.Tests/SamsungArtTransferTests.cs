using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

// The file framing of the TV's one-off socket: 4-byte big-endian header length, JSON header, bytes.
public class SamsungArtTransferTests
{
    // A file as the TV frames it; its header numbers are strings.
    private static byte[] TvFile(string id, int num, int total, byte[] data)
    {
        var header = Encoding.UTF8.GetBytes(
            $"{{\"connection_id\":\"1\",\"secKey\":\"k\",\"version\":\"0.0.1\",\"fileID\":\"{id}\",\"fileName\":\"x_{id}.jpg\",\"fileType\":\"jpg\",\"num\":\"{num}\",\"total\":\"{total}\",\"fileLength\":\"{data.Length}\"}}");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, header.Length);
        return [.. prefix, .. header, .. data];
    }

    [Fact]
    public async Task ReadFiles_reads_every_announced_file_by_picture_id()
    {
        var a = new byte[] { 0xFF, 0xD8, 1, 2, 3 };
        var b = new byte[] { 0xFF, 0xD8, 9 };
        var stream = new MemoryStream([.. TvFile("MY_F0010", 0, 2, a), .. TvFile("MY_F0011", 1, 2, b), 99, 99]);

        var files = await SamsungArtTransfer.ReadFilesAsync(stream, CancellationToken.None);

        Assert.Equal(2, files.Count);
        Assert.Equal(a, files["MY_F0010"]);
        Assert.Equal(b, files["MY_F0011"]);
    }

    [Fact]
    public async Task ReadFiles_stops_at_the_end_of_the_stream_when_the_tv_leaves_a_file_out()
    {
        // Three announced, the last never comes: the TV skips a picture it has no thumbnail for.
        var stream = new MemoryStream([.. TvFile("A", 0, 3, [1]), .. TvFile("B", 1, 3, [2])]);

        var files = await SamsungArtTransfer.ReadFilesAsync(stream, CancellationToken.None);

        Assert.Equal(["A", "B"], files.Keys.Order());
    }

    [Fact]
    public async Task ReadFiles_gives_up_waiting_for_a_next_file_that_never_starts()
    {
        var silent = new SilentAfter(TvFile("A", 0, 2, [1, 2]));

        var files = await SamsungArtTransfer.ReadFilesAsync(silent, CancellationToken.None, TimeSpan.FromMilliseconds(100));

        Assert.Equal([1, 2], Assert.Single(files).Value);
    }

    [Fact]
    public async Task ReadFiles_of_an_empty_stream_is_empty()
    {
        Assert.Empty(await SamsungArtTransfer.ReadFilesAsync(new MemoryStream(), CancellationToken.None));
    }

    [Fact]
    public async Task ReadFiles_refuses_an_absurd_header()
    {
        var stream = new MemoryStream([0x7F, 0xFF, 0xFF, 0xFF, 1, 2, 3]);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => SamsungArtTransfer.ReadFilesAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task ReadFiles_fails_when_a_file_is_cut_short()
    {
        var whole = TvFile("A", 0, 1, new byte[100]);
        var stream = new MemoryStream(whole[..^10]);

        await Assert.ThrowsAsync<EndOfStreamException>(
            () => SamsungArtTransfer.ReadFilesAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task WriteFile_frames_header_and_bytes_with_the_key_the_tv_gave()
    {
        var data = new byte[] { 0xFF, 0xD8, 0xFF, 7, 7, 7 };
        var stream = new MemoryStream();

        await SamsungArtTransfer.WriteFileAsync(stream, data, "jpg", "gdtkhlfj", CancellationToken.None);

        var written = stream.ToArray();
        var headerLength = BinaryPrimitives.ReadInt32BigEndian(written);
        using var header = JsonDocument.Parse(written.AsMemory(4, headerLength));
        var h = header.RootElement;
        Assert.Equal(0, h.GetProperty("num").GetInt32());
        Assert.Equal(1, h.GetProperty("total").GetInt32());
        Assert.Equal(data.Length, h.GetProperty("fileLength").GetInt32());
        Assert.Equal("image", h.GetProperty("fileName").GetString());
        Assert.Equal("jpg", h.GetProperty("fileType").GetString());
        Assert.Equal("gdtkhlfj", h.GetProperty("secKey").GetString());
        Assert.Equal("0.0.1", h.GetProperty("version").GetString());
        Assert.Equal(data, written[(4 + headerLength)..]);
    }

    // Delivers its content, then neither data nor an end: a socket the TV leaves open.
    private sealed class SilentAfter(byte[] content) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, ct);
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }
}
