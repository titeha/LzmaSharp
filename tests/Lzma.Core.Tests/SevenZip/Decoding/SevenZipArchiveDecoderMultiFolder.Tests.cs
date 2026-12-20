using System.Text;

using Lzma.Core.Checksums;
using Lzma.Core.Lzma2;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

public sealed class SevenZipArchiveDecoderMultiFolderTests
{
  [Fact]
  public void DecodeToArray_ДваФайла_ДваFolder_Lzma2Copy_ВозвращаетИсходныеБайты()
  {
    byte[] file1Bytes = [1, 2, 3, 4, 5, 6, 7];
    byte[] file2Bytes = [10, 20, 30, 40, 50];

    const string file1Name = "a.bin";
    const string file2Name = "b.bin";

    byte[] archive = Build7zArchive_MultiFolder_Lzma2Copy([(file1Name, file1Bytes), (file2Name, file2Bytes)]);

    SevenZipArchiveDecodeResult r = SevenZipArchiveDecoder.DecodeToArray(
      archive,
      out SevenZipDecodedFile[] files,
      out int bytesConsumed);

    Assert.Equal(SevenZipArchiveDecodeResult.Ok, r);
    Assert.Equal(archive.Length, bytesConsumed);

    Assert.NotNull(files);
    Assert.Equal(2, files.Length);

    Assert.Equal(file1Name, files[0].Name);
    Assert.Equal(file1Bytes, files[0].Bytes);

    Assert.Equal(file2Name, files[1].Name);
    Assert.Equal(file2Bytes, files[1].Bytes);
  }

  // C14b: the operation ceiling refuses on the sum of DECLARED unpack sizes BEFORE any folder is
  // decoded and before the result list is allocated. Scale comes from the folder count and a small
  // explicit limit, not from gigabytes: 4 folders x 512 KiB = 2 MiB total, limit 1 MiB.
  [Fact]
  public void DecodeToArray_OperationCeiling_RefusesBeforeAllocation()
  {
    byte[] archive = BuildFourFolderArchive();
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = 1 << 20 };

    long before = GC.GetAllocatedBytesForCurrentThread();
    var result = SevenZipArchiveDecoder.DecodeToArray(archive, options, out _, out _);
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, result);
    // Measured: GREEN 2 100 240 bytes (header parse + the reader's packed-region copy, which happens
    // before any folder decoding); RED with the check removed 14 505 992 bytes (four 512 KiB folders
    // decoded plus copies). 4 MiB separates them with margin on both sides.
    Assert.True(allocated < 4 * 1024 * 1024, $"allocated {allocated} bytes — refusal came after folder decoding");
  }

  // Default (null) must not change behaviour: every folder is below the per-folder floor, so the
  // same archive decodes Ok even though its total exceeds 1 MiB.
  [Fact]
  public void DecodeToArray_OperationCeilingNull_DecodesOk()
  {
    byte[] archive = BuildFourFolderArchive();

    Assert.Null(SevenZipDecodeOptions.Default.MaxOperationUnpackBytes);
    var result = SevenZipArchiveDecoder.DecodeToArray(archive, SevenZipDecodeOptions.Default, out SevenZipDecodedFile[] files, out _);

    Assert.Equal(SevenZipArchiveDecodeResult.Ok, result);
    Assert.Equal(4, files.Length);
  }

  // The comparison is strict (>): a ceiling exactly equal to the declared total passes.
  [Fact]
  public void DecodeToArray_OperationCeiling_ExactTotalPasses_OneLessRefuses()
  {
    byte[] archive = BuildFourFolderArchive();
    const long total = 4L * 512 * 1024;

    var exact = new SevenZipDecodeOptions { MaxOperationUnpackBytes = total };
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveDecoder.DecodeToArray(archive, exact, out _, out _));

    var below = new SevenZipDecodeOptions { MaxOperationUnpackBytes = total - 1 };
    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported,
        SevenZipArchiveDecoder.DecodeToArray(archive, below, out _, out _));
  }

  // The operation ceiling is ADDITIONAL: it must not replace or relax the per-folder limit.
  [Fact]
  public void DecodeToArray_OperationCeiling_DoesNotRelaxPerFolderLimit()
  {
    byte[] archive = BuildFourFolderArchive();
    var options = new SevenZipDecodeOptions
    {
      MaxOperationUnpackBytes = long.MaxValue,
      MaxInMemoryFolderUnpackBytes = 1024, // each folder declares 512 KiB > 1 KiB
    };

    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported,
        SevenZipArchiveDecoder.DecodeToArray(archive, options, out _, out _));
  }

  // C14c: extraction to disk refuses on the operation ceiling BEFORE the first file-system mutation.
  // Both the span and the stream route share ExtractHeaderToDirectory, so both must refuse.
  [Fact]
  public void ExtractToDirectory_OperationCeiling_RefusesBeforeAnyFilesystemMutation()
  {
    byte[] archive = BuildFourFolderArchive();
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = 1 << 20 };
    string dest = NewTempDir();

    try
    {
      var result = SevenZipArchiveDecoder.ExtractToDirectory(archive, options, dest, overwrite: false);

      Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, result);
      Assert.False(Directory.Exists(dest), "destination must not be created when the ceiling refuses");
    }
    finally { TryDeleteTree(dest); }
  }

  [Fact]
  public void ExtractToDirectoryFromStream_OperationCeiling_RefusesBeforeAnyFilesystemMutation()
  {
    byte[] archive = BuildFourFolderArchive();
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = 1 << 20 };
    string dest = NewTempDir();

    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      var result = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(ms, options, dest, overwrite: false);

      Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, result);
      Assert.False(Directory.Exists(dest), "destination must not be created when the ceiling refuses");
    }
    finally { TryDeleteTree(dest); }
  }

  [Fact]
  public void ExtractToDirectory_OperationCeilingNull_ExtractsAll()
  {
    byte[] archive = BuildFourFolderArchive();
    string dest = NewTempDir();

    try
    {
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectory(
          archive, SevenZipDecodeOptions.Default, dest, overwrite: false));
      Assert.Equal(4, Directory.GetFiles(dest).Length);
    }
    finally { TryDeleteTree(dest); }
  }

  // Partial extraction: folders without a selected file are not decoded, so their declared volume
  // must NOT count against the operation ceiling. Selecting one 512 KiB file with a 1 MiB ceiling
  // passes even though the whole archive declares 2 MiB.
  [Fact]
  public void ExtractToDirectory_OperationCeiling_PartialCountsOnlyDecodedFolders()
  {
    byte[] archive = BuildFourFolderArchive();
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = 1 << 20 };
    string dest = NewTempDir();

    try
    {
      var result = SevenZipArchiveDecoder.ExtractToDirectory(
          archive, options, dest, overwrite: false, out _, null, default, null, name => name == "f0.bin");

      Assert.Equal(SevenZipArchiveDecodeResult.Ok, result);
      Assert.True(File.Exists(Path.Combine(dest, "f0.bin")));
      Assert.Equal(512 * 1024, new FileInfo(Path.Combine(dest, "f0.bin")).Length);
      Assert.False(File.Exists(Path.Combine(dest, "f1.bin")));
    }
    finally { TryDeleteTree(dest); }
  }

  private static string NewTempDir()
      => Path.Combine(Path.GetTempPath(), "lzs-c14c-" + Guid.NewGuid().ToString("N"));

  private static void TryDeleteTree(string path)
  {
    try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
  }

  private static byte[] BuildFourFolderArchive()
  {
    var files = new (string Name, byte[] Bytes)[4];
    for (int i = 0; i < 4; i++)
      files[i] = ($"f{i}.bin", new byte[512 * 1024]);
    return Build7zArchive_MultiFolder_Lzma2Copy(files);
  }

  private static byte[] Build7zArchive_MultiFolder_Lzma2Copy(params (string Name, byte[] Bytes)[] files)
  {
    if (files is null || files.Length == 0)
      throw new ArgumentException("Нужно передать хотя бы один файл.", nameof(files));

    const int dictionarySize = 1 << 20;

    // Для простоты используем одинаковые настройки LZMA2 для всех folder'ов.
    byte propertiesByte = 0;

    var packedStreams = new List<byte>(4096);
    var packSizes = new ulong[files.Length];
    var folderUnpackSizes = new ulong[files.Length];
    var fileNames = new string[files.Length];

    for (int i = 0; i < files.Length; i++)
    {
      fileNames[i] = files[i].Name;
      folderUnpackSizes[i] = (ulong)files[i].Bytes.Length;

      byte[] packed = Lzma2CopyEncoder.Encode(files[i].Bytes, dictionarySize, out propertiesByte);

      packSizes[i] = (ulong)packed.Length;
      packedStreams.AddRange(packed);
    }

    SevenZipCoderInfo coder = SevenZipLzma2Coder.Create(propertiesByte);
    byte[] headerBytes = Build7zHeader(fileNames, packSizes, folderUnpackSizes, coder);

    uint nextHeaderCrc = Crc32.Compute(headerBytes);
    var signatureHeader = new SevenZipSignatureHeader(
      NextHeaderOffset: (ulong)packedStreams.Count,
      NextHeaderSize: (ulong)headerBytes.Length,
      NextHeaderCrc: nextHeaderCrc);

    byte[] archive = new byte[
      SevenZipSignatureHeader.Size +
      packedStreams.Count +
      headerBytes.Length];

    signatureHeader.Write(archive);

    Buffer.BlockCopy(
      src: packedStreams.ToArray(),
      srcOffset: 0,
      dst: archive,
      dstOffset: SevenZipSignatureHeader.Size,
      count: packedStreams.Count);

    Buffer.BlockCopy(
      src: headerBytes,
      srcOffset: 0,
      dst: archive,
      dstOffset: SevenZipSignatureHeader.Size + packedStreams.Count,
      count: headerBytes.Length);

    return archive;
  }

  private static byte[] Build7zHeader(string[] fileNames, ulong[] packSizes, ulong[] folderUnpackSizes, SevenZipCoderInfo coder)
  {
    var output = new List<byte>(512);

    WriteNid(output, SevenZipNid.Header);

    WriteStreamsInfo(output, packSizes, folderUnpackSizes, coder);
    WriteFilesInfo(output, fileNames);

    WriteNid(output, SevenZipNid.End);

    return [.. output];
  }

  private static void WriteStreamsInfo(List<byte> output, ulong[] packStreamSizes, ulong[] folderUnpackSizes, SevenZipCoderInfo coder)
  {
    WriteNid(output, SevenZipNid.MainStreamsInfo);

    WritePackInfo(output, packStreamSizes);
    WriteUnpackInfo(output, folderUnpackSizes, coder);

    // SubStreamsInfo не пишем: в этом сценарии на каждый folder приходится ровно один unpack-stream.

    WriteNid(output, SevenZipNid.End);
  }

  private static void WritePackInfo(List<byte> output, ulong[] packStreamSizes)
  {
    WriteNid(output, SevenZipNid.PackInfo);

    // PackPos
    WriteEncodedUInt64(output, 0);

    // NumPackStreams
    WriteEncodedUInt64(output, (ulong)packStreamSizes.Length);

    // Size
    WriteNid(output, SevenZipNid.Size);
    foreach (ulong s in packStreamSizes)
      WriteEncodedUInt64(output, s);

    // End
    WriteNid(output, SevenZipNid.End);
  }

  private static void WriteUnpackInfo(List<byte> output, ulong[] folderUnpackSizes, SevenZipCoderInfo coder)
  {
    WriteNid(output, SevenZipNid.UnpackInfo);

    // Folder
    WriteNid(output, SevenZipNid.Folder);

    // NumFolders
    WriteEncodedUInt64(output, (ulong)folderUnpackSizes.Length);

    // External
    WriteByte(output, 0);

    for (int folderIndex = 0; folderIndex < folderUnpackSizes.Length; folderIndex++)
      WriteFolder(output, coder);

    // CodersUnpackSize
    WriteNid(output, SevenZipNid.CodersUnpackSize);
    foreach (ulong unpackSize in folderUnpackSizes)
      WriteEncodedUInt64(output, unpackSize);

    // End
    WriteNid(output, SevenZipNid.End);
  }

  private static void WriteFolder(List<byte> output, SevenZipCoderInfo coder)
  {
    // NumCoders
    WriteEncodedUInt64(output, 1);

    WriteCoderInfo(output, coder);

    // BindPairs: NumBindPairs = TotalOutStreams - 1
    ulong numBindPairs = coder.NumOutStreams - 1;
    for (ulong i = 0; i < numBindPairs; i++)
    {
      WriteEncodedUInt64(output, 0);
      WriteEncodedUInt64(output, i + 1);
    }

    // NumPackedStreams = TotalInStreams - NumBindPairs.
    // Для NumPackedStreams == 1 список PackedStreams не записываем (его не ждёт SevenZipUnpackInfoReader).

  }

  private static void WriteCoderInfo(List<byte> output, SevenZipCoderInfo coder)
  {
    int methodIdSize = coder.MethodId.Length;

    if (methodIdSize is < 1 or > 15)
      throw new InvalidOperationException("MethodId.Length должен быть в диапазоне [1..15].");

    byte mainByte = (byte)(methodIdSize & 0x0F);

    // IsComplexCoder
    if (coder.NumInStreams != 1 || coder.NumOutStreams != 1)
      mainByte |= 0x10;

    // HasAttributes
    if (coder.Properties.Length > 0)
      mainByte |= 0x20;

    WriteByte(output, mainByte);
    WriteBytes(output, coder.MethodId);

    if (coder.Properties.Length > 0)
    {
      WriteEncodedUInt64(output, (ulong)coder.Properties.Length);
      WriteBytes(output, coder.Properties);
    }

    if ((mainByte & 0x10) != 0)
    {
      WriteEncodedUInt64(output, coder.NumInStreams);
      WriteEncodedUInt64(output, coder.NumOutStreams);
    }
  }

  private static void WriteFilesInfo(List<byte> output, string[] fileNames)
  {
    WriteNid(output, SevenZipNid.FilesInfo);

    WriteEncodedUInt64(output, (ulong)fileNames.Length);

    // Name
    WriteNid(output, SevenZipNid.Name);

    byte[] payload = BuildNamesPayload(fileNames);

    // Property size (payload + external byte)
    WriteEncodedUInt64(output, (ulong)(payload.Length + 1));

    // External
    WriteByte(output, 0);

    WriteBytes(output, payload);

    // End
    WriteNid(output, SevenZipNid.End);
  }

  private static byte[] BuildNamesPayload(string[] fileNames)
  {
    var sb = new StringBuilder();
    foreach (string name in fileNames)
    {
      sb.Append(name);
      sb.Append('\0');
    }

    return Encoding.Unicode.GetBytes(sb.ToString());
  }

  private static void WriteNid(List<byte> output, byte nid) => output.Add(nid);

  private static void WriteByte(List<byte> output, byte value) => output.Add(value);

  private static void WriteBytes(List<byte> output, ReadOnlySpan<byte> bytes)
  {
    for (int i = 0; i < bytes.Length; i++)
      output.Add(bytes[i]);
  }

  private static void WriteEncodedUInt64(List<byte> output, ulong value)
  {
    Span<byte> buffer = stackalloc byte[9];

    Assert.Equal(
      SevenZipEncodedUInt64.WriteResult.Ok,
      SevenZipEncodedUInt64.TryWrite(value, buffer, out int bytesWritten));

    for (int i = 0; i < bytesWritten; i++)
      output.Add(buffer[i]);
  }
}
