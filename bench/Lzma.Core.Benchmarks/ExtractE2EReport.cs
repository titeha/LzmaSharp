using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

using Lzma.Core.SevenZip;
using Lzma.Core.Zip;

namespace Lzma.Core.Benchmarks;

/// <summary>
/// End-to-end замер маршрутов извлечения «архив → файлы на диске» (7z и ZIP) — единственный способ
/// увидеть цену guard'ов фазы C, потому что бенчмарки кодеков измеряют примитивы, а не маршруты.
/// Фикстура создаётся ОДИН раз и переиспользуется обеими сторонами A/B, чтобы входные байты совпадали;
/// каждая итерация извлекает в свежий каталог и сверяет SHA-256 всех файлов с манифестом.
/// Запуск:
/// <c>dotnet run -c Release --project bench/Lzma.Core.Benchmarks -- extract-e2e &lt;workDir&gt; &lt;variant&gt; [repeats] [sizeMiB] [files]</c>.
/// </summary>
internal static class ExtractE2EReport
{
  // Четыре подкаталога: извлечение создаёт каталоги и проверяет пути, а не только пишет файлы.
  private const int DirCount = 4;

  // Интервал сэмплера пика WorkingSet. Пик определяется с точностью до этого интервала.
  private const int SamplerIntervalMs = 10;

  private const int FileStreamBuffer = 1 << 20;

  // Словарь LZMA2 для фикстуры — как StreamingDictionarySize в маршруте создания приложения.
  private const int Lzma2DictionarySize = 1 << 22;

  private sealed record ManifestEntry(string Name, long Length, string Sha256);

  // GcPauseMs — дельта пауз GC за повтор (GetTotalPauseDuration, мс); Gen0/1/2 — дельта сборок
  // за повтор (CollectionCount). Словари 4 МиБ падают в LOH, поэтому Gen2 важен как индикатор
  // давления. Все три метрики — оценка GC-давления от churn, а не часть wall-clock маршрута.
  private sealed record Sample(
      double Ms, double PeakWorkingSetMiB, double AllocatedMiB,
      double GcPauseMs, int Gen0, int Gen1, int Gen2,
      string Result, int BadFiles);

  public static void Run(string workDir, string variant, int repeats, int sizeMiB, int fileCount)
  {
    if (string.IsNullOrWhiteSpace(workDir))
      throw new ArgumentException("workDir обязателен.", nameof(workDir));
    if (repeats < 1 || sizeMiB < 1 || fileCount < 1)
      throw new ArgumentException("repeats, sizeMiB и files должны быть ≥ 1.");

    Directory.CreateDirectory(workDir);
    workDir = Path.GetFullPath(workDir);

    Console.WriteLine($"extract-e2e: variant={variant}, repeats={repeats}, sizeMiB={sizeMiB}, files={fileCount}");
    Console.WriteLine($"  workDir:     {workDir}");
    Console.WriteLine($"  runtime:     {RuntimeInformation.FrameworkDescription}");
    Console.WriteLine($"  Lzma.Core:   {typeof(SevenZipArchiveDecoder).Assembly.Location}");

    string fixtureDir = Path.Combine(workDir, "fixture");
    Directory.CreateDirectory(fixtureDir);
    List<ManifestEntry> manifest = EnsureFixture(fixtureDir, sizeMiB, fileCount);

    string sevenZipPath = Path.Combine(fixtureDir, "fixture.7z");
    string zipPath = Path.Combine(fixtureDir, "fixture.zip");
    long rawTotal = manifest.Sum(e => e.Length);
    Console.WriteLine($"  фикстура:    {manifest.Count} файлов, {rawTotal:N0} байт сырья; " +
        $"7z {new FileInfo(sevenZipPath).Length:N0} байт, zip {new FileInfo(zipPath).Length:N0} байт");
    Console.WriteLine();

    // Оценка стоимости обнуления словарей: один раз на прогон, отдельно от маршрута извлечения.
    // На каждый folder декодер (LzmaDictionary) обнуляет буфер 4 МиБ через Array.Clear; это нижняя
    // граница временной составляющей churn, которую перепечатка в отчёте P1 не измеряла.
    double memsetMs = MeasureMemsetCost(Lzma2DictionarySize, fileCount);
    Console.WriteLine(
        $"  memset-оценка: {fileCount} × Array.Clear({Lzma2DictionarySize / 1024} КиБ) = {memsetMs:F2} мс " +
        "(оценка вклада обнуления словарей, не часть маршрута)");
    Console.WriteLine();

    // Прогрев: по одному незаписываемому проходу на маршрут, чтобы JIT и первый touch аллокаций
    // не попали в измеряемые повторы (первый замер заметно дороже — видно по smoke-прогону).
    foreach (string route in new[] { "7z", "zip" })
    {
      Sample warmup = MeasureOnce(route, repeat: 0, sevenZipPath, zipPath, "warmup", workDir, manifest);
      Console.WriteLine($"  прогрев {route}: {warmup.Ms:F1} мс, {warmup.Result} (не записывается)");
    }

    Console.WriteLine();

    var samples = new Dictionary<string, List<Sample>>
    {
      ["7z"] = [],
      ["zip"] = [],
    };

    for (int repeat = 1; repeat <= repeats; repeat++)
    {
      foreach (string route in new[] { "7z", "zip" })
      {
        Sample sample = MeasureOnce(route, repeat, sevenZipPath, zipPath, variant, workDir, manifest);
        samples[route].Add(sample);

        Console.WriteLine($"  {route,-4} #{repeat}: {sample.Ms,9:F1} мс  peak {sample.PeakWorkingSetMiB,7:F1} МиБ  " +
            $"alloc {sample.AllocatedMiB,7:F1} МиБ  {sample.Result}" +
            (sample.BadFiles == 0 ? "" : $"  ОШИБКА: {sample.BadFiles} файлов не совпали"));
      }
    }

    string csvPath = Path.Combine(workDir, $"results-{variant}.csv");
    WriteCsv(csvPath, variant, repeats, sizeMiB, fileCount, rawTotal, samples);

    Console.WriteLine();
    foreach (string route in new[] { "7z", "zip" })
      PrintSummary(route, samples[route]);
    Console.WriteLine($"CSV: {csvPath}");
  }

  private static Sample MeasureOnce(
      string route,
      int repeat,
      string sevenZipPath,
      string zipPath,
      string variant,
      string workDir,
      List<ManifestEntry> manifest)
  {
    string dest = Path.Combine(workDir, $"out-{variant}-{route}-{repeat}");

    // Каталог назначения НЕ создаём заранее: извлечению передаётся несуществующий путь, как в тестах
    // и в приложении. Создание каталога — часть измеряемой операции.
    if (Directory.Exists(dest))
      Directory.Delete(dest, recursive: true);

    // Пауза на остывание и сброс GC-состояния: гибридный CPU даёт разные цифры на горячем пакете.
    Thread.Sleep(1500);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    double gcPauseBefore = GC.GetTotalPauseDuration().TotalMilliseconds;
    int gen0Before = GC.CollectionCount(0);
    int gen1Before = GC.CollectionCount(1);
    int gen2Before = GC.CollectionCount(2);
    long peak = 0;

    using var cancel = new CancellationTokenSource();
    var sampler = new Thread(() => SamplePeakWorkingSet(cancel.Token, ref peak))
    {
      IsBackground = true,
      Name = "e2e-peak-sampler",
    };
    sampler.Start();

    var stopwatch = Stopwatch.StartNew();
    string result = route == "7z"
        ? Extract7z(sevenZipPath, dest).ToString()
        : ExtractZip(zipPath, dest);
    stopwatch.Stop();

    cancel.Cancel();
    sampler.Join();

    long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    double gcPause = GC.GetTotalPauseDuration().TotalMilliseconds - gcPauseBefore;
    int gen0 = GC.CollectionCount(0) - gen0Before;
    int gen1 = GC.CollectionCount(1) - gen1Before;
    int gen2 = GC.CollectionCount(2) - gen2Before;
    int badFiles = VerifyExtracted(dest, manifest);

    try
    {
      Directory.Delete(dest, recursive: true);
    }
    catch (IOException ex)
    {
      Console.WriteLine($"  (каталог {dest} не удалён: {ex.Message})");
    }

    return new Sample(
        stopwatch.Elapsed.TotalMilliseconds,
        Volatile.Read(ref peak) / (1024.0 * 1024.0),
        allocated / (1024.0 * 1024.0),
        gcPause,
        gen0,
        gen1,
        gen2,
        result,
        badFiles);
  }

  private static double MeasureMemsetCost(int dictionarySize, int folderCount)
  {
    // Оценка стоимости обнуления словарей между folder'ами. Буфер выделяется один раз (не учитывается
    // в дельте аллокаций повторов) и очищается folderCount раз — по одному Array.Clear на folder.
    byte[] buffer = new byte[dictionarySize];
    var stopwatch = Stopwatch.StartNew();
    for (int i = 0; i < folderCount; i++)
      Array.Clear(buffer, 0, buffer.Length);
    stopwatch.Stop();
    return stopwatch.Elapsed.TotalMilliseconds;
  }

  private static void SamplePeakWorkingSet(CancellationToken token, ref long peak)
  {
    using var process = Process.GetCurrentProcess();

    while (true)
    {
      long workingSet = process.WorkingSet64;
      if (workingSet > Volatile.Read(ref peak))
        Volatile.Write(ref peak, workingSet);

      if (token.WaitHandle.WaitOne(SamplerIntervalMs))
        return;
    }
  }

  private static SevenZipArchiveDecodeResult Extract7z(string archivePath, string destinationDirectory)
  {
    using var archive = new FileStream(
        archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileStreamBuffer);

    // Измеряется поведение ПО УМОЛЧАНИЮ: opt-in пределы (C10/C14) не включаются.
    return SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
        archive, SevenZipDecodeOptions.Default, destinationDirectory, overwrite: true);
  }

  private static string ExtractZip(string archivePath, string destinationDirectory)
  {
    using var archive = new FileStream(
        archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileStreamBuffer);

    ZipReadResult read = ZipStreamReader.ReadCentralDirectory(archive, out ZipStreamEntry[] entries);
    if (read != ZipReadResult.Ok)
      return $"ReadCentralDirectory={read}";

    archive.Position = 0;
    return ZipStreamExtractor.ExtractToDirectory(archive, entries, destinationDirectory, overwrite: true).ToString();
  }

  private static List<ManifestEntry> EnsureFixture(string fixtureDir, int sizeMiB, int fileCount)
  {
    string manifestPath = Path.Combine(fixtureDir, "manifest.tsv");
    string sevenZipPath = Path.Combine(fixtureDir, "fixture.7z");
    string zipPath = Path.Combine(fixtureDir, "fixture.zip");

    if (File.Exists(manifestPath) && File.Exists(sevenZipPath) && File.Exists(zipPath))
      return ReadManifest(manifestPath);

    long totalBytes = (long)sizeMiB * 1024 * 1024;
    if (totalBytes / fileCount < 1)
      throw new ArgumentException($"Слишком много файлов ({fileCount}) для {sizeMiB} МиБ.");

    // Один детерминированный буфер режется на файлы: содержимое файлов различается (иначе сжатие
    // вырождается), а фикстура воспроизводима.
    byte[] raw = BenchData.MakeTextLike(sizeMiB * 1024 * 1024);
    int perFile = (int)(totalBytes / fileCount);

    var names = new List<string>(fileCount);
    var chunks = new List<byte[]>(fileCount);
    var manifest = new List<ManifestEntry>(fileCount);

    for (int i = 0; i < fileCount; i++)
    {
      int offset = i * perFile;
      int length = i == fileCount - 1 ? raw.Length - offset : perFile;
      byte[] chunk = new byte[length];
      Array.Copy(raw, offset, chunk, 0, length);

      string name = $"dir{i % DirCount}/file{i:D5}.bin";
      names.Add(name);
      chunks.Add(chunk);
      manifest.Add(new ManifestEntry(name, length, Sha256Hex(chunk)));
    }

    raw = [];

    var sevenZipEntries = new List<SevenZipStreamingEntry>(fileCount);
    var zipEntries = new List<ZipStreamingEntry>(fileCount);

    for (int i = 0; i < fileCount; i++)
    {
      byte[] chunk = chunks[i];
      sevenZipEntries.Add(new SevenZipStreamingEntry(names[i], chunk.Length, () => new MemoryStream(chunk, writable: false)));
      zipEntries.Add(new ZipStreamingEntry(names[i], chunk.Length, () => new MemoryStream(chunk, writable: false)));
    }

    // Потоковый writer — тот же путь, которым архив создаёт приложение; потоковый маршрут извлечения
    // поддерживает именно такую форму (одиночные LZMA2-folder'ы).
    using (var sevenZipOutput = File.Create(sevenZipPath))
    {
      SevenZipArchiveWriteResult sevenZipResult = SevenZipArchiveWriter.BuildLzma2ArchiveToStream(
          sevenZipEntries, sevenZipOutput, Lzma2DictionarySize);
      if (sevenZipResult != SevenZipArchiveWriteResult.Ok)
        throw new InvalidOperationException($"Не удалось построить 7z-фикстуру: {sevenZipResult}");
    }

    using (var zipOutput = File.Create(zipPath))
    {
      ZipWriteResult zipResult = ZipStreamWriter.Write(zipEntries, zipOutput);
      if (zipResult != ZipWriteResult.Ok)
        throw new InvalidOperationException($"Не удалось построить ZIP-фикстуру: {zipResult}");
    }

    WriteManifest(manifestPath, manifest);
    Console.WriteLine($"  фикстура создана: {manifestPath}");
    return manifest;
  }

  private static int VerifyExtracted(string destinationDirectory, List<ManifestEntry> manifest)
  {
    int bad = 0;

    foreach (ManifestEntry entry in manifest)
    {
      string path = Path.Combine(destinationDirectory, entry.Name.Replace('/', Path.DirectorySeparatorChar));

      if (!File.Exists(path))
      {
        bad++;
        continue;
      }

      var info = new FileInfo(path);
      if (info.Length != entry.Length)
      {
        bad++;
        continue;
      }

      using var file = File.OpenRead(path);
      if (Sha256Hex(file) != entry.Sha256)
        bad++;
    }

    return bad;
  }

  private static string Sha256Hex(byte[] data)
      => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static string Sha256Hex(Stream data)
      => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static void WriteManifest(string path, List<ManifestEntry> manifest)
  {
    var builder = new StringBuilder();
    foreach (ManifestEntry entry in manifest)
      builder.Append(entry.Name).Append('\t').Append(entry.Length).Append('\t').Append(entry.Sha256).Append('\n');
    File.WriteAllText(path, builder.ToString(), Encoding.UTF8);
  }

  private static List<ManifestEntry> ReadManifest(string path)
  {
    var manifest = new List<ManifestEntry>();

    foreach (string line in File.ReadAllLines(path))
    {
      if (line.Length == 0)
        continue;

      string[] parts = line.Split('\t');
      if (parts.Length != 3)
        throw new InvalidDataException($"Строка манифеста повреждена: {line}");

      manifest.Add(new ManifestEntry(parts[0], long.Parse(parts[1], CultureInfo.InvariantCulture), parts[2]));
    }

    return manifest;
  }

  private static void WriteCsv(
      string path,
      string variant,
      int repeats,
      int sizeMiB,
      int fileCount,
      long rawTotal,
      Dictionary<string, List<Sample>> samples)
  {
    var builder = new StringBuilder();
    builder.Append("variant,route,repeat,ms,peak_working_set_mib,total_allocated_mib,gc_pause_ms,gen0,gen1,gen2,result,bad_files\n");

    foreach ((string route, List<Sample> list) in samples)
    {
      for (int i = 0; i < list.Count; i++)
      {
        Sample s = list[i];
        builder.Append(variant).Append(',')
            .Append(route).Append(',')
            .Append(i + 1).Append(',')
            .Append(s.Ms.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
            .Append(s.PeakWorkingSetMiB.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
            .Append(s.AllocatedMiB.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
            .Append(s.GcPauseMs.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
            .Append(s.Gen0).Append(',')
            .Append(s.Gen1).Append(',')
            .Append(s.Gen2).Append(',')
            .Append(s.Result).Append(',')
            .Append(s.BadFiles).Append('\n');
      }
    }

    File.WriteAllText(path, builder.ToString(), Encoding.UTF8);

    Console.WriteLine($"# variant={variant} repeats={repeats} sizeMiB={sizeMiB} files={fileCount} rawBytes={rawTotal}");
  }

  private static void PrintSummary(string route, List<Sample> list)
  {
    double[] ms = [.. list.Select(s => s.Ms).Order()];
    double[] peak = [.. list.Select(s => s.PeakWorkingSetMiB).Order()];
    double[] alloc = [.. list.Select(s => s.AllocatedMiB).Order()];
    double pauseSum = list.Sum(s => s.GcPauseMs);
    int gen0Sum = list.Sum(s => s.Gen0);
    int gen1Sum = list.Sum(s => s.Gen1);
    int gen2Sum = list.Sum(s => s.Gen2);

    Console.WriteLine($"{route}: N={list.Count}  ms min/median/max = {ms[0]:F1} / {Median(ms):F1} / {ms[^1]:F1}  " +
        $"peakWS median {Median(peak):F1} МиБ  alloc median {Median(alloc):F1} МиБ  " +
        $"результаты: {string.Join(",", list.Select(s => s.Result).Distinct())}  " +
        $"GC пауза сумма {pauseSum:F2} мс, Gen0 {gen0Sum}, Gen1 {gen1Sum}, Gen2 {gen2Sum}  " +
        $"ошибок сверки: {list.Sum(s => s.BadFiles)}");
  }

  private static double Median(double[] ordered)
      => ordered.Length % 2 == 1
        ? ordered[ordered.Length / 2]
        : (ordered[ordered.Length / 2 - 1] + ordered[ordered.Length / 2]) / 2.0;
}
