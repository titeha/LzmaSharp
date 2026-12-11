using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lzma.Core.SevenZip;
using Lzma.Core.Zip;
using Xunit;

namespace Lzma.Core.Tests.Zip;

/// <summary>
/// Потоковое шифрование ZIP (WinZip-AES): создать зашифрованный архив → прочитать каталог (детект AES)
/// → извлечь с правильным/неверным/пустым паролем. Интероп с 7-Zip — живой прогон.
/// </summary>
public sealed class ZipStreamEncryptionTests
{
  private static ZipStreamingEntry F(string name, byte[] c)
      => new(name, c.LongLength, () => new MemoryStream(c, writable: false));

  private static string TempDir() => Path.Combine(Path.GetTempPath(), "lzs-zipenc-" + Guid.NewGuid().ToString("N"));

  [Fact]
  public void Зашифровать_Прочитать_Извлечь_RoundTrip()
  {
    byte[] text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("секретный текст ", 500)));  // → Deflate
    var rnd = new Random(3); byte[] noise = new byte[2000]; rnd.NextBytes(noise);                      // → Store
    byte[] password = Encoding.UTF8.GetBytes("пароль-P@ss");

    using var ms = new MemoryStream();
    Assert.Equal(ZipWriteResult.Ok, ZipStreamWriter.Write(
        [F("docs/secret.txt", text), F("blob.bin", noise)], ms,
        progress: null, token: default, currentFile: null, maxDegreeOfParallelism: 0, password: password));

    byte[] archive = ms.ToArray();

    // Каталог: члены помечены зашифрованными.
    using (var read = new MemoryStream(archive, writable: false))
    {
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));
      Assert.Equal(2, entries.Length);
      Assert.All(entries, e => Assert.True(e.IsEncrypted));
    }

    // Извлечение с ПРАВИЛЬНЫМ паролем.
    string dest = TempDir();
    try
    {
      using var read = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));
      Assert.Equal(ZipExtractResult.Ok,
          ZipStreamExtractor.ExtractToDirectory(read, entries, dest, overwrite: false, currentFile: null, token: default, progress: null, password: password));

      Assert.Equal(text, File.ReadAllBytes(Path.Combine(dest, "docs", "secret.txt")));
      Assert.Equal(noise, File.ReadAllBytes(Path.Combine(dest, "blob.bin")));
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
  }

  [Fact]
  public void Извлечь_НеверныйПароль_WrongPassword()
  {
    byte[] data = Encoding.UTF8.GetBytes("данные");
    using var ms = new MemoryStream();
    ZipStreamWriter.Write([F("a.txt", data)], ms, null, default, null, 0, Encoding.UTF8.GetBytes("right"));

    using var read = new MemoryStream(ms.ToArray(), writable: false);
    Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));

    string dest = TempDir();
    try
    {
      var r = ZipStreamExtractor.ExtractToDirectory(read, entries, dest, false, null, default, null, Encoding.UTF8.GetBytes("wrong"));
      Assert.Equal(ZipExtractResult.WrongPassword, r);
      Assert.False(Directory.Exists(dest)); // откат
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
  }

  // C7: an encrypted deflate member declares 16 bytes but really expands to ~256 KiB. The second
  // output path (encrypted member) must be budgeted like the plain one: the maximum reported
  // BytesProcessed must stay <= 16. Only the declared size in the central directory is lowered;
  // the member HMAC does not cover that field, so TryDecrypt still passes and decompression hits
  // the budget.
  // OBSERVABILITY LIMIT (verified by the executor and by the team lead): before the fix this path
  // reported progress only on success, so on the size-mismatch failure it reported nothing and this
  // assertion passed pre-fix as well. It is therefore a post-fix guard, not a pre-fix RED by itself.
  // The pair of tests here and in C7_EncryptedDeflate_ProgressNotDoubleCounted now covers two things:
  // "the write path goes through the budgeted wrapper at all" (the report-count assertion
  // reports.Count >= 2, genuinely RED) and "the budget value is live" (this maxReported <= 16
  // assertion, which fails if the budget is neutered). Note: a revert to an unwrapped write is NOT a
  // compile error — the pre-fix branch simply never constructs the wrapper, so it compiles unchanged.
  [Fact]
  public void C7_RED_EncryptedDeflate_ActualOverDeclared_MaxProgressBounded()
  {
    byte[] payload = new byte[256 * 1024]; // ~256 KiB of zeros -> deflate compresses it to a few bytes
    byte[] password = Encoding.UTF8.GetBytes("пароль-P@ss");

    using var ms = new MemoryStream();
    Assert.Equal(ZipWriteResult.Ok, ZipStreamWriter.Write(
        [F("secret.txt", payload)], ms,
        progress: null, token: default, currentFile: null, maxDegreeOfParallelism: 0, password: password));

    byte[] archive = ms.ToArray();
    PatchDeclaredUncompressedSize(archive, 16);

    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = TempDir();
    try
    {
      using var read = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(
          read, entries, dest, overwrite: false, currentFile: null, token: default, progress, password);

      Assert.Equal(ZipExtractResult.InvalidData, result);
      long maxReported = reports.Count == 0 ? 0L : reports.Max(r => r.BytesProcessed);
      Assert.True(maxReported <= 16, $"maximum reported BytesProcessed {maxReported} exceeds the declared 16");
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
  }

  // C7: a legitimate encrypted deflate member: the final reported size must equal the real
  // uncompressed size, not twice that. This pins the removal of the manual processed[0] += written
  // accounting now that the wrapper accounts for it. Progress is collected with a real collector
  // (not null), so double accounting would be visible.
  [Fact]
  public void C7_EncryptedDeflate_ProgressNotDoubleCounted()
  {
    byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("секретная строка для сжатия ", 4000)));
    byte[] password = Encoding.UTF8.GetBytes("пароль-P@ss");

    using var ms = new MemoryStream();
    Assert.Equal(ZipWriteResult.Ok, ZipStreamWriter.Write(
        [F("secret.txt", payload)], ms,
        progress: null, token: default, currentFile: null, maxDegreeOfParallelism: 0, password: password));

    byte[] archive = ms.ToArray();

    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = TempDir();
    try
    {
      using var read = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));

      Assert.Equal(ZipExtractResult.Ok,
          ZipStreamExtractor.ExtractToDirectory(
              read, entries, dest, overwrite: false, currentFile: null, token: default, progress, password));

      Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dest, "secret.txt")));
      long finalReported = reports.Count == 0 ? 0L : reports[^1].BytesProcessed;
      Assert.Equal(payload.LongLength, finalReported);

      // C7b (review M1): the write path must go through the budgeted wrapper. The wrapper reports
      // per 64 KiB output chunk, so a legit 208000-byte member yields 4 reports; the pre-fix branch
      // reported exactly once (after the whole member decoded). This discriminates a revert of the
      // encrypted deflate branch, which the maxReported<=16 assertion does not.
      Assert.True(reports.Count >= 2, $"reports={reports.Count} (pre-fix code reported only once)");
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
  }

  // C7: lowers the declared uncompressed size (4 bytes LE) in the first central-directory record
  // (offset +24 from the 0x02014b50 signature). The signature is located by scanning.
  private static void PatchDeclaredUncompressedSize(byte[] archive, int declaredUncompressed)
  {
    int sig = FindCentralDirectorySignature(archive);
    Assert.True(sig >= 0, "central directory signature 0x02014b50 not found");
    BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(sig + 24, 4), (uint)declaredUncompressed);
  }

  private static int FindCentralDirectorySignature(byte[] data)
  {
    Span<byte> sig = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(sig, 0x02014b50);
    for (int i = 0; i + sig.Length <= data.Length; i++)
      if (data.AsSpan(i, sig.Length).SequenceEqual(sig))
        return i;
    return -1;
  }

  // Synchronous IProgress (not System.Progress) so the reports arrive before the assertions.
  private sealed class SyncProgress(Action<SevenZipProgress> onReport) : IProgress<SevenZipProgress>
  {
    public void Report(SevenZipProgress value) => onReport(value);
  }

  [Fact]
  public void Извлечь_БезПароля_WrongPassword()
  {
    byte[] data = Encoding.UTF8.GetBytes("данные");
    using var ms = new MemoryStream();
    ZipStreamWriter.Write([F("a.txt", data)], ms, null, default, null, 0, Encoding.UTF8.GetBytes("pw"));

    using var read = new MemoryStream(ms.ToArray(), writable: false);
    Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries));

    string dest = TempDir();
    try
    {
      var r = ZipStreamExtractor.ExtractToDirectory(read, entries, dest, false, null, default, null, password: null);
      Assert.Equal(ZipExtractResult.WrongPassword, r);
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
  }
}
