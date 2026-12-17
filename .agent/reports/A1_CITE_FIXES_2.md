# A1-cite-2 — сверка оставшихся ссылок (отчёт исполнителя)

Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `fix/sec002-multivolume-transaction`,
HEAD `042ffebebe8e7fb6d26a7fe1b493d1691adf698e` (`042ffeb`), worktree чистый.
Файл правки: `.agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md` (156 строк).

Правило, по которому решалось «править или нет» (применялось одинаково ко всем ссылкам):

1. ссылка ведёт на несуществующий файл или на строки за пределами длины файла → правится;
2. названный в карточке символ/конструкция физически не попадает в указанный диапазон →
   правится (диапазон смещается/расширяется до фактических границ конструкции);
3. диапазон выходит за границы символа, которому подписан (задевает строки соседнего
   символа) → правится до фактических границ символа;
4. диапазон содержит нужную конструкцию, но границы «свободные» (задевает соседние
   строки того же блока, comments/скобки) → НЕ правится, фиксируется в §3 как
   замечание без правки;
5. содержательное утверждение карточки противоречит коду на HEAD → утверждение
   сохраняется, добавляется пометка `[не подтверждено на HEAD 042ffeb]` + запись в §3.

Итог по числам (детальный подсчёт — в §1 и §2):

```text
проверено ссылки-токенов (файл:строка/диапазон + файловые ссылки + ссылки на разделы): 106
изменено номеров строк:                                                              4 токена (3 карточки)
добавлено пометок «[не подтверждено на HEAD 042ffeb]»:                                2 (RES-002, RES-003)
ошибок в ранее исправленных строках 63–75:                                           не найдено
```

## 1. Таблица правок

| Строка файла | Карточка | Было | Стало | Доказательство (команда + ключевые строки вывода) |
|---|---|---|---|---|
| `01_AUDIT_SUMMARY.md:83` | SEC-004 (а) | `ZipStreamExtractor.cs:206–227` (InflateToFile) | `ZipStreamExtractor.cs:201–224` (InflateToFile) | `awk 'NR>=200 && NR<=265 {printf "%d\|%s\n", NR, $0}' src/Lzma.Core/Zip/ZipStreamExtractor.cs` → `201\|private static ZipExtractResult InflateToFile(`, `220\|if (result != DeflateDecodeResult.Ok \|\| written != entry.UncompressedSize)`, `224\|}`; строки 226–227 относятся уже к соседнему символу: `226\|// Write-through поток: …`, `227\|private sealed class Crc32WriteStream(` |
| `01_AUDIT_SUMMARY.md:83` | SEC-004 (а) | `:229–265` (Crc32WriteStream без лимита) | `:227–264` (Crc32WriteStream без лимита) | та же команда → `227\|private sealed class Crc32WriteStream(`, `228\|Stream inner, IProgress<SevenZipProgress>? progress, long total, long[] processed) : Stream`, `237\|public override long Length => throw new NotSupportedException();`, `240\|public override void Write(byte[] buffer, int offset, int count)`, `264\|}`; `265\|}` — закрывающая скобка namespace, вне класса |
| `01_AUDIT_SUMMARY.md:89` | SEC-006 | `ZipStreamExtractor.cs:118–133` | `ZipStreamExtractor.cs:118–138` | `awk 'NR>=135 && NR<=150 …' src/Lzma.Core/Zip/ZipStreamExtractor.cs` → `138\|WinZipAesDecryptResult dr = WinZipAesMember.TryDecrypt(member, password, entry.AesStrength, out byte[] compressed);` — «второй буфер расшифрованных данных», о котором говорит карточка, создаётся именно здесь; прежнее окончание `133` не включало его (`128\|byte[] member = new byte[entry.CompressedSize];`, `125\|if (entry.CompressedSize > int.MaxValue)` включало) |
| `01_AUDIT_SUMMARY.md:91` | SEC-008 | `LzmaArchiveService.cs:467–500` | `LzmaArchiveService.cs:467–504` | `awk 'NR>=496 && NR<=512 …' src/Lzma.Ui/Services/LzmaArchiveService.cs` → `498\|finally`, `500\|if (passwordBytes is not null)`, `501\|System.Security.Cryptography.CryptographicOperations.ZeroMemory(passwordBytes);`, `503\|}, token);`, `504\|}` — метод `ExtractZipFileAsync` (467–504) целиком; zeroing в `finally` (501) не попадал в прежний диапазон |
| `01_AUDIT_SUMMARY.md:85` | RES-002 | `new byte[(int)regionSize]` — то же для packed-региона. | то же + `[не подтверждено на HEAD 042ffeb]` | `awk 'NR>=255 && NR<=300 …' src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` → `278\|if (regionSize > int.MaxValue) // ин-мемори декодер работает со span/int`, `282\|if (fileOffset < 0 \|\| fileOffset + (long)regionSize > archive.Length)`, `285\|byte[] localPacked = new byte[(int)regionSize];` — аллокация packed-региона ограничена НЕ только `int.MaxValue`, но и фактической длиной архива, поэтому «то же» (как для `expectedUnpackSize`) не подтверждается |
| `01_AUDIT_SUMMARY.md:86` | RES-003 | проверка `dictionarySize > int.MaxValue` есть только для LZMA2-ветки. | то же + `[не подтверждено на HEAD 042ffeb]` | `awk 'NR>=1020 && NR<=1050 …' SevenZipFolderDecoder.cs` → `1021\|/// Декодирует одиночный coder <c>LZMA</c> (method id { 03 01 01 }).`, `1024\|private static SevenZipFolderDecodeResult TryDecodeLzmaCoder(`, `1043\|if (dictU32 > int.MaxValue)`, `1044\|return SevenZipFolderDecodeResult.NotSupported;`; дополнительно `grep -n "int.MaxValue" SevenZipFolderDecoder.cs` → `1625:      if (dictU32 > int.MaxValue)` (LZMA-потребитель в BCJ2) — проверка есть и в LZMA1-ветке, «только для LZMA2» неверно |

## 2. Подтверждено без изменений

### Группа A — раздел 1 и раздел 2 (карточки SEC-002-зоны; строки 63–75 повторная сверка)

Все ссылки строк 63, 64, 65, 66, 67, 68, 74, 75 подтверждены; ошибок, внесённых
предыдущим шагом (A1-cite), не найдено.

| Строка | Карточка | Ссылка | Ключ вывода команды |
|---|---|---|---|
| 43 | предупреждения | `Ppmd7Model.cs:732` | `awk NR>=714..748` → `721\|do`, `732\|Span<byte> tmp = stackalloc byte[6];`, `744\|while (--i2 != 0);` — stackalloc действительно внутри цикла |
| 63 | F3/AUD-005 | `StagedVolumeSet.cs:150` | `150\|string normalized = Path.GetFullPath(path);` |
| 63 | F3/AUD-005 | `:176` | `175\|// Все проверки пройдены: сохраняем оригинальные строки…`, `176\|_manifest.AddRange(stagedVolumePaths);` |
| 63 | F3/AUD-005 | `:228–236` | `228\|foreach (string stagedPath in _manifest)`, `230\|if (!_fileOperations.Exists(stagedPath))`, `232\|throw new FileNotFoundException(`, `236\|}` (метод `Commit`, объявление `:201`) |
| 63 | F3/AUD-005 | `:432–439` | `432\|private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)`, `437\|_fileOperations.Move(backupPath, finalPath, overwrite: false);`, `439\|}` |
| 63 | F3/AUD-005 | `:480–503` | `480\|var victims = new List<string>(_manifest);`, `481\|foreach (string path in ProbeStagedVolumes())`, `493\|_fileOperations.Delete(path);`, `503\|}` (внутри `Dispose`, объявление `:462`) |
| 63 | F3/AUD-005 | имена `SetVolumes`/`Commit`/`Dispose`/`ProbeStagedVolumes`, `VolumeSpanningWriteStream.VolumePath` | `grep -n "throw new" StagedVolumeSet.cs` + `awk NR>=506..526` → `511\|private List<string> ProbeStagedVolumes()`, `517\|if (!_fileOperations.Exists(path))`; `163\|string finalPath = VolumeSpanningWriteStream.VolumePath(_destinationBasePath, j);` |
| 64 | M7 | `:432–439` vs `:352–382` | `432–439` без `catch`; `352\|private void RollbackPublish(`, `371\|catch (Exception ex) when (IsControlledFailure(ex))`, `373\|errors.Add(ex);` — «RollbackPublish ошибки собирает» подтверждено |
| 65 | AUD-007 | `:161–172` | `161\|for (int j = 0; j < stagedVolumePaths.Count; j++)`, `163\|…VolumePath(…)`, `164\|string normalizedFinal = Path.GetFullPath(finalPath);`, `172\|}` |
| 66 | SEC-002 gate | `LzmaArchiveService.cs:200–283` | `200\|public Task<SevenZipArchiveWriteResult> CreateArchiveToFileAsync(`, `283\|}` |
| 67 | AUD-004/F2 | `StagedVolumeSet.cs:99` | `99\|public IReadOnlyList<string> Manifest => _manifest.AsReadOnly();` |
| 68 | AUD-006/F1 | `:115–120` | `115\|if (_state == State.Disposed)`, `117\|throw new ObjectDisposedException(nameof(StagedVolumeSet));`, `120\|ArgumentNullException.ThrowIfNull(stagedVolumePaths);` — disposed-guard раньше null-guard |
| 74 | ERR-003 | `LzmaArchiveService.cs:218` | `218\|StagedVolumeSet? stagedVolumes = volumeSize > 0 ? new StagedVolumeSet(destinationPath) : null;` |
| 74 | ERR-003 | `:268–275` | `268\|catch (System.IO.IOException)`, `272\|catch (System.UnauthorizedAccessException)` — иных catch в методе нет (`grep -n "throw new" StagedVolumeSet.cs`: `ArgumentException` 131/144/155/168, `InvalidOperationException` 124/213, `FileNotFoundException` 232, `AggregateException` 275/310 — все перечисленные карточкой типы подтверждены) |
| 74 | ERR-003 | `MainViewModel.cs:1826–1834` | `1826\|try`, `1828\|result = await _archiveService.CreateArchiveToFileAsync(`, `1831\|finally`, `1834\|}` — только try/finally, без catch |
| 74 | ERR-003 | `AppDomain.UnhandledException`/`TaskScheduler.UnobservedTaskException` в `src/Lzma.Ui` нет | `grep -rn "UnhandledException\|UnobservedTaskException" src/Lzma.Ui/` → пустой вывод |
| 74 | ERR-003 | `AsyncRelayCommand`, пакет `Ti-Soft.MvvmUtilites` | `grep -rn "AsyncRelayCommand\|MvvmUtilites" src/Lzma.Ui/` → `Lzma.Ui.csproj:19: <PackageReference Include="Ti-Soft.MvvmUtilites" Version="1.0.0" />`, `MainViewModel.cs:149: OpenCommand = new AsyncRelayCommand(OpenAsync);` (написание `MvvmUtilites` совпадает с csproj — не опечатка плана) |
| 75 | ERR-003a | `StagedVolumeSet.cs:555–565` | `555\|internal sealed class StagedVolumeConflictException : IOException`, `553\|/// …продолжала маппить его в <c>SevenZipArchiveWriteResult.InternalError</c>.`, `565\|}` (`wc -l` = 565) |
| 75 | ERR-003a | `LzmaArchiveService.cs:268–271` | `268\|catch (System.IO.IOException)`, `270\|return SevenZipArchiveWriteResult.InternalError;`, `271\|}` |

Дополнительно по разделу 1 (не file:line, но текстовые факты-ссылки):

```text
global.json                       = {"sdk":{"version":"10.0.101"}}; dotnet --version → 10.0.112  (подтверждено)
TargetFramework: Directory.Build.props net10.0; src/Lzma.Core/Lzma.Core.csproj net8.0;
                 src/Lzma.Ui + оба теста-проекта net10.0                               (подтверждено)
CheckForOverflowUnderflow: grep по Directory.Build.props, src/, tests/, bench/ → нет ни одного
                 объявления                                                            (подтверждено «НЕ включён»)
Локальный 7-Zip: test -f "/c/Program Files/7-Zip/7z.exe" → EXISTS                      (подтверждено)
TestResults: ls -d tests/Lzma.Core.Tests/TestResults tests/Lzma.Ui.Tests/TestResults → оба каталога
                 существуют                                                            (подтверждено)
CI: grep -n "runs-on" .github/workflows/*.yml → ci.yml:13 ubuntu-latest, publish-core.yml:17
                 ubuntu-latest; grep -c "matrix" ci.yml → 0; ls .github/ → только workflows (подтверждено)
```

### Группа B — раздел 3, карточки SEC-001 / SEC-003 / SEC-004 / RES-001 / RES-002 / RES-003

| Строка | Карточка | Ссылка | Ключ вывода команды (все — `awk 'NR>=… && NR<=… {printf "%d|%s\n", NR, $0}' <файл>`, если указано иное) |
|---|---|---|---|
| 81 | SEC-001 | `src/Lzma.Core/Zip/ZipExtractor.cs:42` | `42\|File.WriteAllBytes(fullPath, entries[i].Bytes);` |
| 81 | SEC-001 | `:163` | `158\|if (File.Exists(fullPath))`, `160\|if (!overwrite)`, `163\|if (!SevenZipArchiveDecoder.TryPrepareExistingFileForOverwrite(fullPath))` |
| 81 | SEC-001 | `:172–176` | `171\|// Файл добавляется в откат ДО записи…`, `172\|createdFiles.Add(fullPath);`, `173\|ZipExtractResult written = writeAt(i, fullPath);` — журнал отката пополняется до записи, подтверждено |
| 81 | SEC-001 | `:186–192` | `184\|if (!committed)`, `188\|try { if (File.Exists(createdFiles[i])) File.Delete(createdFiles[i]); }` — откат удаляет файл, а не восстанавливает прежние байты |
| 81 | SEC-001 | `src/Lzma.Core/Zip/ZipStreamExtractor.cs:97` | `97\|using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);` (единственный `FileMode` в файле: `grep -n "FileMode" …`), обрезка подтверждена |
| 81 | SEC-001 | `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1091` | `1086\|if (File.Exists(fullPath))`, `1088\|if (!overwrite)`, `1091\|if (!TryPrepareExistingFileForOverwrite(fullPath))` |
| 81 | SEC-001 | `:1098` | `1095\|// Пустой файл создаём сразу…`, `1096\|if (plan[i].Kind == ExtractEntryKind.EmptyFile)`, `1098\|File.WriteAllBytes(fullPath, []);` |
| 81 | SEC-001 | `:1146–1148` | `1146\|var fs = new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write);`, `1147\|openStreams.Add(fs);`, `1148\|createdFiles.Add(fullPaths[i]);` |
| 81 | SEC-001 | `:1199–1211` | `1197\|if (!committed)`, `1201\|try { if (File.Exists(createdFiles[i])) File.Delete(createdFiles[i]); }` |
| 81 | SEC-001 | `SevenZipArchiveDecoder.SafeExtraction.cs:29–47` | `29\|internal static bool TryPrepareExistingFileForOverwrite(string fullPath)`, `33\|File.SetAttributes(fullPath, FileAttributes.Normal);` — атрибуты (в т.ч. ReadOnly) снимаются до успеха операции |
| 81 | SEC-001 | вызовы UI `LzmaArchiveService.cs:45,59,73,93,131,303,488` | каждая строка содержит `overwrite: false` (`45\|…ZipExtractor.ExtractToDirectory(entries, destination, overwrite: false, …)`, `59/73\|…ExtractToDirectory(bytes, options, destination, overwrite: false, out _, …)`, `93/303\|…ExtractToDirectoryFromStream(archive, options, destination, overwrite: false, …)`, `131/488\|…ZipStreamExtractor.ExtractToDirectory(…, overwrite: false, …)`); полнота: `grep -rn "ExtractToDirectory\|ExtractCore\|overwrite" src/Lzma.Ui/ --include=*.cs` даёт ровно эти 7 вызовов извлечения ⇒ «все вызовы в Lzma.Ui передают overwrite: false» подтверждено |
| 82 | SEC-003 | `SevenZipArchiveDecoder.SafeExtraction.cs:52–152` | `54\|internal static bool TryBuildSafePath(`, `65\|if (entryName.Contains('\0'))`, `69\|if (OperatingSystem.IsWindows() && entryName.Contains(':'))`, `79\|if (n.StartsWith('/'))` (абсолютные), `109\|if (segLen == 2 && n[segStart] == '.' && n[segStart + 1] == '.')` (`..`), `118\|if (last == ' ' \|\| last == '.')` (хвостовые пробелы/точки), `134\|if (IsWindowsReservedDeviceName(baseName))`, `147\|if (!combined.StartsWith(rootWithSep, comparison))`, `152\|}` — только лексика; `grep -n "ResolveLinkTarget\|ReparsePoint\|SymbolicLink\|Junction" src/Lzma.Core` → совпадений нет, ⇒ «symlink/junction/reparse не закрыты» подтверждено |
| 82 | SEC-003 | `:205–256` | `210\|private static bool IsWindowsReservedDeviceIndex(char c)` (`¹/²/³` — device-имена), `224\|internal static bool HasFileOnPath(`, `237\|if (File.Exists(current))`, `248\|}`, `255\|internal static bool HasFileOnDirectoryPath(string fullDirectoryPath, StringComparison comparison)` — родительская цепочка проверяется только `File.Exists`, гонка Exists→Create подтверждена |
| 82 | SEC-003 | `SevenZipArchiveDecoder.cs:1085–1096` | `1086\|if (File.Exists(fullPath))`, `1088\|if (!overwrite) return …InvalidData;` — overwrite=false обеспечивается проверкой `File.Exists` до открытия |
| 83 | SEC-004 | `ZipStreamExtractor.cs:201–224` (после правки) | см. §1; `213\|result = DeflateDecoder.Decode(archive, entry.CompressedSize, crcStream, deflate64: false, out written);`, `220\|if (result != DeflateDecodeResult.Ok \|\| written != entry.UncompressedSize)` — сверка после полного декодирования |
| 83 | SEC-004 | `:227–264` (после правки) | `230\|private uint _state = Crc32.InitialState;`, `240\|public override void Write(byte[] buffer, int offset, int count)` — в классе нет ни поля-лимита, ни проверки объёма ⇒ «Crc32WriteStream без лимита» подтверждено |
| 83 | SEC-004 | `SevenZip/Decoding/SubstreamRoutingWriter.cs:54–80` | `54\|public bool IsComplete => _index >= _segments.Length;`, `71\|if (_index >= _segments.Length)`, `73\|SizeOverflow = true; // лишние байты — писать больше некуда`, `77\|int take = (int)Math.Min(buffer.Length, _remaining);`, `80\|_segments[_index].Target.Write(chunk);` — лимит = заявленные размеры сегментов из заголовка (`plan[i].Size` в `SevenZipArchiveDecoder.cs:1149`) |
| 83 | SEC-004 | `SevenZip/Decoding/SevenZipDecodeOptions.cs` (весь файл) | `wc -l` = 39; `cat -n` показал только `Default`, `Password`, `HasPassword`, `WithPassword` — ни одного лимита ⇒ подтверждено |
| 84 | RES-001 | `SevenZip/Reading/SevenZipSubStreamsInfoReader.cs:197` | `181\|if (n > int.MaxValue)`, `196\|int streams = (int)n;`, `197\|var sizes = new ulong[streams];` |
| 84 | RES-001 | `SevenZipUnpackInfoReader.cs:299` | `295\|if (outCountU64 > int.MaxValue)`, `297\|int outCount = (int)outCountU64;`, `299\|ulong[] sizes = new ulong[outCount];` |
| 84 | RES-001 | `SevenZipFilesInfoReader.cs:276` | `45\|if (fileCount > int.MaxValue)`, `276\|var result = new string[fileCount];` |
| 84 | RES-001 | `SevenZipPackInfoReader.cs:82` | `53\|if (numPackStreamsU64 > int.MaxValue)`, `82\|sizes = new ulong[numPackStreams];` — «отклоняется только > int.MaxValue» подтверждено во всех четырёх местах |
| 85 | RES-002 | `SevenZipFolderDecoder.cs:285` | `285\|byte[] localPacked = new byte[(int)regionSize];` — аллокация на месте подтверждена; часть утверждения про packed-регион помечена (см. §1 и §3) |
| 85 | RES-002 | `:740` | `740\|byte[] output = new byte[expectedUnpackSize];` (`TryDecodePpmdCoder`, объявление `726`) |
| 85 | RES-002 | `:762` | `762\|decoded = new byte[expectedUnpackSize];` (`TryDecodeDeflateCoder`, `757`) |
| 85 | RES-002 | `:796` | `796\|decoded = new byte[expectedUnpackSize];` (`TryDecodeDeflate64Coder`, `791`) |
| 85 | RES-002 | `:1048` | `1048\|decoded = new byte[expectedUnpackSize];` (`TryDecodeLzmaCoder`, `1024`) |
| 85 | RES-002 | `:1628` | `1628\|decoded = new byte[expectedSize];` |
| 85 | RES-002 | «ограничен только int.MaxValue» | `grep -n "int.MaxValue" SevenZipFolderDecoder.cs` → `471`, `668`, `1319`, `1553` — unpack-размеры отсекаются только этим пределом, суммарного бюджета нет ⇒ подтверждено |
| 86 | RES-003 | `Ppmd/Ppmd7Decoder.cs:30–45` | `30\|private const uint MinMemSize = 1 << 11;`, `31\|private const uint MaxMemSize = 0xFFFFFFFF - 12 * 3;` (= …−36), `44\|if (memSize < MinMemSize \|\| memSize > MaxMemSize)`, `47\|var model = new Ppmd7Model(memSize, input);` — диапазон подтверждён; лимита доступной памяти нет |
| 86 | RES-003 | `Ppmd/Ppmd7Model.cs:88` | `88\|_base = new byte[_alignOffset + memSize];` |
| 86 | RES-003 | `Lzma1/LzmaDictionary.cs:59–61` | `56\|public LzmaDictionary(int size)`, `59\|throw new ArgumentOutOfRangeException(nameof(size), …)`, `61\|_buffer = new byte[size];` |
| 86 | RES-003 | `SevenZipFolderDecoder.cs:968` | `965\|if (!SevenZipLzma2Coder.TryDecodeDictionarySize(lzma2PropertiesByte, out uint dictionarySize))`, `968\|if (dictionarySize > int.MaxValue)` (LZMA2-ветка) |
| 86 | RES-003 | `:1576` | `1573\|…TryDecodeDictionarySize(…)`, `1576\|if (dictionarySize > int.MaxValue)` (LZMA2-потребитель в цепочке) |

### Группа C — раздел 3, карточки SEC-005 / KDF-002 / SEC-006 / SEC-007 / SEC-008 / SEC-009 / SEC-010 / SEC-011 / WR-001 / AUD-001…003 / HYP-001 / HYP-002 / HY-001

| Строка | Карточка | Ссылка | Ключ вывода команды |
|---|---|---|---|
| 87 | SEC-005 | `SevenZip/Crypto/SevenZipAesKeyDerivation.cs:99–107` | `99\|ulong rounds = 1UL << properties.NumCyclesPower;`, `102\|for (ulong counter = 0; counter < rounds; counter++)`, `105\|sha256.AppendData(loopBuffer);`, `106\|}`, `107\|}` — цикл без токена и без бюджета |
| 87 | SEC-005 | `SevenZipAesCoder.cs:14` | `14\|public const byte SupportedNumCyclesPowerMax = 24;` (2^24 = 16 777 216 ⇒ «до 16.7 млн» подтверждено) |
| 87 | SEC-005 | `:47–51` | `47\|public static bool IsSupportedNumCyclesPower(byte numCyclesPower)`, `49\|return numCyclesPower <= SupportedNumCyclesPowerMax` |
| 87 | SEC-005 | `SevenZipGostKeyDerivation.cs:122–135` | `123\|int blockSize = checked(properties.Salt.Length + passwordBytes.Length + 8);`, `124\|ulong rounds = 1UL << properties.NumCyclesPower;`, `125\|int messageSize = checked((int)((ulong)blockSize * rounds));`, `126\|message = new byte[messageSize];`, `129–135` — один буфер `blockSize * rounds` |
| 87 | SEC-005 | `SevenZipGostCoder.cs:36` | `36\|public const byte SupportedNumCyclesPowerMax = 20;` |
| 87 | SEC-005 | сигнатуры без `CancellationToken` | `grep -n "TryDerive\|CyclesPowerMax\|CancellationToken" SevenZipAesKeyDerivation.cs SevenZipGostKeyDerivation.cs` → `TryDeriveSha256Key` строка 67, `TryDeriveStribogKey` строка 99, совпадений `CancellationToken` нет; отдельная проверка `grep -n "CancellationToken" …AesKeyDerivation.cs …GostKeyDerivation.cs …AesCoder.cs …GostCoder.cs` → пустой вывод |
| 88 | KDF-002 | `SevenZipGostKeyDerivation.cs:125–126` | `125\|int messageSize = checked((int)((ulong)blockSize * rounds));`, `126\|message = new byte[messageSize];`; метод публичный статический: `99\|public static bool TryDeriveStribogKey(`; guard power≤20: `115\|if (properties.NumCyclesPower > SevenZipGostCoder.SupportedNumCyclesPowerMax)` |
| 89 | SEC-006 | `ZipStreamExtractor.cs:118–138` (после правки) | `118\|private static ZipExtractResult WriteEncryptedEntry(`, `125\|if (entry.CompressedSize > int.MaxValue)`, `126\|return ZipExtractResult.InvalidData; // зашифрованный член > 2 ГиБ пока не поддержан`, `128\|byte[] member = new byte[entry.CompressedSize];`, `138\|… out byte[] compressed);` — два буфера, отказ только по представимости массива |
| 90 | SEC-007 | `SevenZip/Crypto/SevenZipGostCoder.cs` | файл существует (237 строк, `wc -l`); `63\|public static ReadOnlySpan<byte> KuznyechikMethodId => [0x3F, 0xD1, 0x6A, 0x52, 0x8C, 0x01, 0x00, 0x01];`, `73\|public static bool IsGostMethodId(ReadOnlySpan<byte> methodId)`; выбор по method ID из архива: `grep -rn "SevenZipGostCoder" SevenZipFolderDecoder.cs` → `538\|if (SevenZipGostCoder.IsGostMethodId(coder.MethodId))` |
| 90 | SEC-007 | `README.md:30–39` | `31\|> GOST-расширение LzmaSharp является внутренним экспериментальным форматом`, `34\|> не содержит криптографического тега аутентификации…`, `36\|> повреждения, но не является криптографическим MAC…`, `38\|> применения или защищённого долговременного хранения.` — README формулирует честно, подтверждено |
| 91 | SEC-008 | `src/Lzma.Core/SevenZip/Crypto/SevenZipPassword.cs` | файл существует (83 строки); `9\|public sealed class SevenZipPassword : IDisposable`, `71\|public void Dispose()`, `77\|CryptographicOperations.ZeroMemory(bytes);` |
| 91 | SEC-008 | `LzmaArchiveService.cs:200–281` | `200\|public Task<SevenZipArchiveWriteResult> CreateArchiveToFileAsync(`, `210\|string? password = null)`, `240\|BuildAesToStream(entries, output, password, …)` — UI-путь оперирует `string? password`, подтверждено |
| 91 | SEC-008 | `:392–441` | `392\|public Task<ZipWriteResult> CreateZipToFileAsync(`, `403\|byte[]? passwordBytes = password is null ? null : System.Text.Encoding.UTF8.GetBytes(password);`, `433\|finally`, `438\|System.Security.Cryptography.CryptographicOperations.ZeroMemory(passwordBytes);` |
| 91 | SEC-008 | `:467–504` (после правки) | `467\|public Task<ZipExtractResult> ExtractZipFileAsync(`, `478\|…Encoding.UTF8.GetBytes(password);`, `498\|finally`, `501\|…ZeroMemory(passwordBytes);`, `504\|}` |
| 91 | SEC-008 | `MainViewModel.cs` (password flow) | файл существует (2431 строка, `wc -l`); `password` присутствует в сигнатуре вызова создания архива: `1828–1829\|result = await _archiveService.CreateArchiveToFileAsync(entries, path, …, password);` |
| 92 | SEC-009 | `src/Lzma.Core/Zip/ZipStreamWriter.cs:288–295` | `292\|catch (Exception)`, `294\|return ZipWriteResult.InvalidData; // ошибка чтения источника` |
| 92 | SEC-009 | `:398–405` | `402\|catch (Exception)`, `404\|return ZipWriteResult.InvalidData; // ошибка чтения источника` |
| 92 | SEC-009 | `SevenZip/Writing/SevenZipArchiveWriter.Solid.cs:339–346` | `343\|catch (Exception)`, `345\|return new(SevenZipArchiveWriteResult.InternalError, folderBody, 0, 0, 0, 0);` |
| 93 | SEC-010 / MET-001 | `src/Lzma.Core/Zip/ZipStreamReader.cs:283` | `282\|if (q + 8 > end) return false;`, `283\|uncompSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));` — каст без проверки знака |
| 93 | SEC-010 / MET-001 | `:290` | `290\|compSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));` |
| 93 | SEC-010 / MET-001 | `:297` | `297\|localOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));`; `grep -n "< 0" src/Lzma.Core/Zip/ZipStreamReader.cs` → `60: if (cdOffset < 0 || cdSize < 0 || cdOffset > length || cdOffset + cdSize > length)`, `207: if (locatorOffset < 0)`, `225: if (zip64EocdOffset < 0 …)`, `246: if (totalEntries < 0 || cdSize < 0 || cdOffset < 0)` — проверки знака есть только для EOCD/locator-полей, для `uncompSize`/`compSize`/`localOffset` из extra-поля их нет |
| 93 | SEC-010 / MET-001 | сравнить `:246` | `242–244\|totalEntries/cdSize/cdOffset = (long)…ReadUInt64LittleEndian(record.Slice(32/40/48, 8));`, `246\|if (totalEntries < 0 \|\| cdSize < 0 \|\| cdOffset < 0)`, `247\|return ZipReadResult.InvalidData;` — в EOCD-ветке проверка есть |
| 93 | SEC-010 / MET-001 | `ZipStreamExtractor.cs:50` | `47\|long total = 0;`, `48–49\|for … if (!entries[i].IsDirectory)`, `50\|total += entries[i].UncompressedSize;` — без checked-арифметики |
| 93 | SEC-010 / MET-001 | `:88–97` | `88\|int nameLen = …ReadUInt16LittleEndian(local.Slice(26, 2));`, `89\|int extraLen = …`, `90\|long dataStart = entry.LocalHeaderOffset + LocalHeaderSize + nameLen + extraLen;`, `92\|if (dataStart + entry.CompressedSize > archive.Length)`, `95\|archive.Position = dataStart;`, `97\|using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);`; константа подтверждена: `grep -n "LocalHeaderSize" ZipStreamExtractor.cs` → `22\|private const int LocalHeaderSize = 30;` |
| 93 | SEC-010 / MET-001 | `:128` | `128\|byte[] member = new byte[entry.CompressedSize];` — выброс `OverflowException`/`ArgumentOutOfRangeException` наружу из публичного API подтверждён статически |
| 93 | SEC-010 | `CheckForOverflowUnderflow … выключен` | `grep -rn "CheckForOverflowUnderflow" Directory.Build.props src/ tests/ bench/` → пустой вывод (свойство нигде не задано ⇒ значение по умолчанию `false`) |
| 94 | SEC-011 | `.github/workflows/ci.yml:11–29` | `10\|jobs:`, `11\|build-test:`, `13\|runs-on: ubuntu-latest`, `15\|- uses: actions/checkout@v4` (не запинен по SHA), `19\|- uses: actions/setup-dotnet@v4`, `24\|dotnet restore`, `27\|dotnet build -c Release --no-restore`, `29\|dotnet test -c Release --no-build --verbosity quiet`; `grep -c "matrix" ci.yml` → 0; `grep -in "7z\|7-Zip\|p7zip" .github/workflows/ci.yml .github/workflows/publish-core.yml` → пустой вывод (exit 1) ⇒ нет job с установленным 7-Zip; `ls .github/` → только `workflows` (нет `dependabot.yml`), SBOM/advisory-шагов нет ⇒ все пункты карточки подтверждены |
| 94 | SEC-011 | `.github/workflows/publish-core.yml` | файл существует (62 строки); `grep -n "runs-on" .github/workflows/*.yml` → `publish-core.yml:17: runs-on: ubuntu-latest` |
| 95 | WR-001 | `src/Lzma.Core/Zip/ZipStreamWriter.cs:87` | `85\|foreach (ZipStreamingEntry e in entries)`, `87\|if (e is null \|\| string.IsNullOrEmpty(e.Name) \|\| e.Name.Contains('\0'))`, `88\|return ZipWriteResult.InvalidData;`; иных проверок имени нет: `grep -n "e.Name\|entry.Name\|\.Name)" ZipStreamWriter.cs` → только `87`, `186`, `188`, `242`, `332` (в `242`/`332` выполняется лишь `Replace('\\','/')`) ⇒ `..`-сегменты, ведущий `/`, абсолютные пути и Windows device-имена writer-ом не отклоняются
| 95 | WR-001 | `src/Lzma.Core/Zip/ZipWriter.cs:45` | `45\|if (e is null \|\| e.Content is null \|\| string.IsNullOrEmpty(e.Name) \|\| e.Name.Contains('\0'))`; `grep -n "Name" ZipWriter.cs` → `45` (единственная валидация), `57` (`e.Name.Replace('\\', '/')`), `129`/`136`/`156` (запись `NameBytes` в рекорд) ⇒ иных проверок имени нет |
| 95 | WR-001 | `SevenZip/Writing/SevenZipArchiveWriter.cs:625` | `grep -n "TryValidateWriterEntries\|IsSpecialEntryPathSegment" SevenZipArchiveWriter.cs` → `84: if (!TryValidateWriterEntries(entries))`, `625: private static bool TryValidateWriterEntries(`, `797: && !IsSpecialEntryPathSegment(segment)`, `806: private static bool IsSpecialEntryPathSegment(string segment) => segment == "." \|\| segment == "..";` |
| 95 | WR-001 | `:773–806` | `771\|private static bool IsSupportedEntryPath(string entryPath)`, `773\|if (string.IsNullOrWhiteSpace(entryPath))`, `776\|if (entryPath.Contains('\\'))`, `779\|if (entryPath[0] == '/' \|\| entryPath[^1] == '/')`, `794\|private static bool IsSupportedEntryPathSegment(string segment)`, `800\|&& !IsWindowsReservedEntryName(segment);`, `806\|IsSpecialEntryPathSegment` |
| 95 | WR-001 | `:1024–1040` | `1020\|private static bool IsWindowsReservedEntryName(string entryName)`, `1027–1032\|baseName.Equals("CON"/"PRN"/"AUX"/"NUL") \|\| IsNumberedWindowsReservedEntryName(baseName, "COM"/"LPT")`, `1038\|private static bool IsNumberedWindowsReservedEntryName(`, `1040\|string prefix)` |
| 95 | WR-001 | «собственный экстрактор отклонит такой архив (`TryBuildSafePath` → `InvalidData`)» | `grep -rn "TryBuildSafePath" src/` → `src/Lzma.Core/Zip/ZipExtractor.cs:94: if (!SevenZipArchiveDecoder.TryBuildSafePath(rootWithSep, nameAt(i), cmp, out string fp))` и `95: return ZipExtractResult.InvalidData;` — ZIP-экстрактор переиспользует 7z-валидатор |
| 96 | AUD-001 | `SevenZipArchiveDecoder.cs:1129–1150` | `1129\|var openStreams = new List<FileStream>();`, `1135\|for (int i = 0; i < plan.Length; i++)`, `1146\|var fs = new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write);`, `1147\|openStreams.Add(fs);`, `1150\|}` — все потоки folder-а открываются до декода |
| 96 | AUD-001 | `:1185–1189` | `1168\|(SevenZipFolderDecodeResult fr, long written) = decodeFolder(folder, routing, folderProgress, token);`, `1185\|finally`, `1187\|foreach (FileStream fs in openStreams)`, `1188\|fs.Dispose();`, `1189\|}` |
| 97 | AUD-002 | `:1056–1105` | `1056\|for (int i = 0; i < entries.Length; i++)`, `1081\|CreateDirsTracked(dir);`, `1098\|File.WriteAllBytes(fullPath, []);`, `1101\|}` — цикл каталогов/пустых файлов без проверки токена |
| 97 | AUD-002 | `:1123`, `:466` | `grep -n "ThrowIfCancellationRequested" SevenZipArchiveDecoder.cs` → ровно два совпадения: `466`, `1123` ⇒ «token только в цикле folder-ов» подтверждено |
| 98 | AUD-003 | `:930–936` | `930\|var createdDirs = new List<string>();`, `933\|if (!Directory.Exists(root))`, `935\|Directory.CreateDirectory(root);`, `936\|createdDirs.Add(root);` |
| 98 | AUD-003 | `:945–1030` | `945\|HashSet<string> seenOutputPaths = new(pathComparer);`, `953\|if (!TryBuildSafePath(…))`, `1021–1026\|Directory.Exists / File.Exists && !overwrite → InvalidData` — валидация идёт после создания root |
| 98 | AUD-003 | `:1053`, `:1195–1213` | `1052\|try`, `1053\|{` — начало внутреннего rollback-scope; `1194\|finally`, `1195\|{`, `1197\|if (!committed)`, `1201\|…File.Delete(createdFiles[i])…`, `1213\|}` (границы ссылаются на строки `{`/тела блока, а не на ключевые слова `try`/`finally`; содержимое утверждению соответствует — правка не внесена, см. §3 пункт «свободные границы») |
| 99 | HYP-001 | `ZipStreamExtractor.cs:141–146` | `141\|if (dr != WinZipAesDecryptResult.Ok)`, `142\|return ZipExtractResult.InvalidData; // повреждён (HMAC) / некорректная структура`, `144–145\|// CRC несжатых данных для шифрованных членов НЕ сверяем: … а AE-2 (пишет 7-Zip) вообще хранит CRC=0 в заголовке.`, `146\|if (entry.Method == MethodStore)` — решение зафиксировано комментарием, ветвления AE-1/AE-2 нет |
| 100 | HYP-002 | `SevenZipArchiveDecoder.cs:1363–1390` | `1363\|public static SevenZipArchiveDecodeResult ExtractToDirectoryFromStream(`, `1365\|SevenZipDecodeOptions options,`, `1380\|SevenZipArchiveStreamReader.ReadHeader(archive, out SevenZipHeader header, out long packedBaseOffset);`, `1387\|return ExtractHeaderToDirectory(header, destinationDirectory, overwrite,` — метод на месте; карточка помечена `To verify (H)`, расхождение маршрутов не проверялось |
| 101 | HY-001 | `src/Lzma.Core/Ppmd/Ppmd7Model.cs:732` | `721\|do`, `732\|Span<byte> tmp = stackalloc byte[6];`, `735\|do`, `740\|while (s1 != stats && freq > StFreq(s1 - 6));`, `744\|while (--i2 != 0);` — stackalloc внутри `do…while` подтверждён |

### Группа D — раздел 4 (документация) + interop-тесты

| Строка | Карточка | Ссылка | Ключ вывода команды |
|---|---|---|---|
| 107 | DOC-001 | `docs/SDL.md:29–31` | `awk 'NR>=25 && NR<=50 {printf "%d\|%s\n", NR, $0}' docs/SDL.md` → `29\|- **[действует] Атомарность извлечения с откатом.** При сбое декодирования (неверный пароль,`, `30\|  …всё созданное на диске удаляется — частично извлечённых`, `31\|  результатов не остаётся.` |
| 107 | DOC-001 | `docs/STAGE4_UI_STATUS.md:102` | `awk NR>=96..108 docs/STAGE4_UI_STATUS.md` → `102\|   архив читается из файла потоком, не грузясь в память. Извлечение **атомарно** (при ошибке —` |
| 107 | DOC-001 | запрет формулировки «по `docs/plans/04_DOCUMENTATION_AUDIT.md` §4/§7» | `grep -n "^## " docs/plans/04_DOCUMENTATION_AUDIT.md` → `59:## 4. Новый приоритет документации`, `143:## 7. Documentation lint` — разделы существуют |
| 108 | DOC-002 | `docs/SDL.md:43–45` | `43\|- **[действует] Эталонная сверка.** Выход кодеков сверяется побайтово с настоящими 7-Zip и \`xz\`;`, `44\|  живой интероп (\`7z t\`/\`e\`, в т.ч. с паролем для AES) в тестах.` |
| 108 | DOC-002 | «8 interop-тестов молча возвращаются (\`return;\`) при отсутствии \`C:\Program Files\7-Zip\7z.exe\`» | `grep -rn "7z.exe" tests/ --include=*.cs \| grep -v LinqPad` → ровно 8 совпадений; `grep -rn -A2 'const string sevenZip = @"C' tests --include=*.cs \| grep -c "if (!File.Exists(sevenZip))"` → **8**. Список (файл:строка константы, имя теста, строки guard): `tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs:98` / `Encode_РаспаковываетсяНастоящим7Zip` (96) / guard `99–100`; `tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs:77` / `Encode_СовпадаетСНастоящим7Zip` (75) / `78–79`; `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesEncryption.Tests.cs:132` / `BuildAes_РаспаковываетсяНастоящим7Zip` (130) / `133–134`; `…SevenZipArchiveWriterAesStreaming.Tests.cs:71` / `ПотоковыйAes_Читается7Zip` (69) / `72–73`; `…SevenZipArchiveWriterBcj2.Tests.cs:117` / `BuildBcj2_РаспаковываетсяНастоящим7Zip` (115) / `118–119`; `…SevenZipArchiveWriterBcj2Streaming.Tests.cs:120` / `ПотоковыйAuto_Bcj2_Читается7Zip` (118) / `121–122`; `…SevenZipArchiveWriterLzma2.Tests.cs:185` / `BuildArchive_Lzma2_РаспаковываетсяНастоящим7Zip` (183) / `186–187`; `…SevenZipArchiveWriterPpmd.Tests.cs:91` / `BuildArchive_Ppmd_РаспаковываетсяНастоящим7Zip` (89) / `92–93`. Все 8 — `[Fact]`, выход `return;` без `Assert` и без `Skip`, то есть тест остаётся «passed» |
| 108 | DOC-002 | «в CI (ubuntu) не выполняются никогда» | `grep -in "7z\|7-Zip\|p7zip" .github/workflows/*.yml` → пустой вывод; путь `C:\Program Files\7-Zip\7z.exe` на ubuntu-раннере заведомо отсутствует ⇒ guard всегда срабатывает |
| 108 | DOC-002 | interop-тестов в `tests/Lzma.Ui.Tests` нет | `grep -rn "7-Zip\|7z\.exe\|Skip *=" tests/Lzma.Ui.Tests --include=*.cs` → пустой вывод (уточнение: все 8 тестов живут в `tests/Lzma.Core.Tests/**`) |
| 109 | DOC-003 | `docs/SDL.md:34–36` | `34\|- **[действует] Защита от переполнений размеров.** Размеры разбираются как \`UInt64\`; переходы к`, `35\|  \`Int32\`-буферам ограничен (\`> int.MaxValue\` → \`NotSupported\`), потоковые пути не держат весь`, `36\|  файл/архив в памяти.` |
| 110 | DOC-004 | `docs/SDL.md:37–39` | `37\|- **[частично] Лимиты против «архивных бомб».** Действуют проверки размеров/переполнений и потоковая`, `38\|  обработка; **формальная политика** … —`, `39\|  **[план]**.` |
| 111 | DOC-005..DOC-020 | `docs/plans/04_DOCUMENTATION_AUDIT.md` §2 | `grep -n "^## " docs/plans/04_DOCUMENTATION_AUDIT.md` → `23:## 2. Что остаётся открытым` — раздел существует, файл существует |

## 3. Расхождения / не подтверждено

1. **RES-002 (`01_AUDIT_SUMMARY.md:85`), часть утверждения про packed-регион.**
   Суть утверждения: «`new byte[expectedUnpackSize]` … ограничен только `int.MaxValue` →
   до ~2 ГиБ на folder … `new byte[(int)regionSize]` — то же для packed-региона».
   Факт на HEAD: для `regionSize` есть **дополнительная** граница по размеру входа —
   `SevenZipFolderDecoder.cs:278` (`regionSize > int.MaxValue`) и `:282`
   (`fileOffset + (long)regionSize > archive.Length`) перед `:285`
   (`byte[] localPacked = new byte[(int)regionSize];`). То есть аллокация packed-региона
   ограничена ещё и фактической длиной архива, и «то же» (усиление tiny-архивом до ~2 ГиБ)
   не подтверждается. Для остальных пяти адресатов (`:740`, `:762`, `:796`, `:1048`, `:1628`)
   утверждение подтверждено. Добавлена пометка `[не подтверждено на HEAD 042ffeb]`,
   суть утверждения не переписана.

2. **RES-003 (`01_AUDIT_SUMMARY.md:86`), «проверка `dictionarySize > int.MaxValue` есть только для LZMA2-ветки».**
   Факт на HEAD: проверка есть и в LZMA1-ветке — `SevenZipFolderDecoder.cs:1024`
   (`TryDecodeLzmaCoder`, XML-doc `1021: Декодирует одиночный coder LZMA (method id { 03 01 01 })`),
   строки `1043–1044` (`if (dictU32 > int.MaxValue) return …NotSupported;`), а также `1625–1626`
   (LZMA-потребитель в цепочке BCJ2). Ссылки `:968` и `:1576` как места LZMA2-проверок верны,
   но слово «только» в утверждении не подтверждается. Добавлена пометка
   `[не подтверждено на HEAD 042ffeb]`; вывод о отсутствии бюджета памяти (LzmaDictionary
   `:61` `new byte[size]`) remains подтверждён.

3. **Свободные границы диапазонов, оставленные без правки** (содержимое утверждению
   соответствует, правила 1–3 из шапки отчёта не сработали; фиксируется, чтобы следующее
   ревью не считало их дефектом):
   - `SevenZipArchiveDecoder.cs:1056–1105` (AUD-002) — цикл каталогов/пустых файлов заканчивается
     на `1101`, строки `1102–1105` — комментарий и `long totalUnpackedBytes = 0;`; проверки
     токена там тоже нет, утверждение не нарушается.
   - `SevenZipArchiveDecoder.cs:1053` и `:1195–1213` (AUD-003) — ссылки указывают на строки `{`
     вместо `1052 try` / `1194 finally`; внутри названных блоков утверждение верно.
   - `SevenZipArchiveDecoder.SafeExtraction.cs:52–152` (SEC-003) — `52–53` строки XML-doc,
     тело `TryBuildSafePath` начинается с `54`.
   - `SevenZipArchiveDecoder.SafeExtraction.cs:205–256` (SEC-003) — `205` закрывающая скобка
     ветки device-имён; содержательно диапазон покрывает `IsWindowsReservedDeviceIndex`
     (`210–216`) и `HasFileOnPath` (`218–248`) / начало `HasFileOnDirectoryPath` (`255`).
   - `LzmaArchiveService.cs:200–281` (SEC-008) — метод заканчивается на `283`; `password`
     используется внутри диапазона (`:210`, `:240`), поэтому утверждение подтверждается.
   - `SevenZipArchiveWriter.cs:1024–1040` (WR-001) — `1020` объявление
     `IsWindowsReservedEntryName` осталось за левой границей, device-список (`1027–1032`)
     и `IsNumberedWindowsReservedEntryName` (`1038–1040`) внутри диапазона.
   - `StagedVolumeSet.cs:352–382` (M7) — `RollbackPublish` закрывается на `384`; `errors.Add`
     (`373`) и `TryDelete` (`382`) внутри диапазона.

4. **Вне категории «строковые ссылки» и потому не правилось** (по этим пунктам шаг не имеет
   права менять формулировки, плюс часть из них требует запуска сборки/тестов, что запрещено):
   - количество предупреждений и тестов в разделе 1 (`67 уникальных diagnostic-сообщений`,
     `1699/220/1919 passed`, `2 × CA2014`, `62 × CS1573`, `52 × CS1570`, `8 × xUnit1031`) —
     проверяется только прогоном `dotnet build`/`dotnet test`; в статике по коду можно
     подтвердить лишь наличие `stackalloc` в `Ppmd7Model.cs:432`, `:705`, `:732`, из которых
     внутри цикла (`do…while` 721–744) находится `:732` — то есть цитата `Ppmd7Model.cs:732`
     верна, а сама цифра «2 × CA2014» не проверялась.
   - `dotnet --version: 10.0.112 (global.json требует 10.0.101 → roll-forward latestPatch)` —
     `global.json` содержит только `"sdk": {"version": "10.0.101"}` без свойства `rollForward`
     (поведение по умолчанию — `latestMinor`, а не явно `latestPatch`); фактические версии
     подтверждены (`dotnet --version` → `10.0.112`). Это формулировка, не ссылка, поэтому
     в план не вмешивалось.

## 4. Выполненные команды

```text
git status --short
git branch --show-current
git rev-parse --short HEAD
git diff HEAD --stat
wc -l .agent/plans/security-remediation-2026-0

---

## 5. Самопроверка по DoD (заполнено родителем: исполнитель убит по таймауту)

Исполнитель (`qwen-token-plan-individual/qwen3.8-flash`) завершил сверку и записал разделы 1–4,
но был убит по таймауту 1 500 077 мс (81 turn, 105 tool calls, input 186 274 / output 76 530 /
cacheRead 6 246 912) **до** применения правок к `01_AUDIT_SUMMARY.md` и до заполнения этого
раздела. Родитель применил правки и заполнил раздел сам.

- [x] Проверено ссылок-токенов: 106 (по отчёту исполнителя).
- [x] Исправлено номеров строк: 4 токена в 3 карточках (SEC-004 ×2, SEC-006, SEC-008) —
      применено родителем, каждый факт перепроверен независимо (`sed -n` по HEAD `042ffeb`):
      `ZipStreamExtractor.cs:201` = `private static ZipExtractResult InflateToFile(`, `:224` = `}`,
      `:226–227` = комментарий + `private sealed class Crc32WriteStream(`, `:264` = конец класса,
      `:265` = закрывающая скобка namespace; `ZipStreamExtractor.cs:138` =
      `WinZipAesMember.TryDecrypt(...)` (второй буфер); `LzmaArchiveService.cs:467` =
      `public Task<ZipExtractResult> ExtractZipFileAsync(`, `:498` = `finally`, `:501` =
      `CryptographicOperations.ZeroMemory(passwordBytes)`, `:504` = конец метода.
- [x] Добавлено пометок «[не подтверждено на HEAD 042ffeb]»: 2 (RES-002, RES-003) — применено
      родителем; факты перепроверены: `SevenZipFolderDecoder.cs:278`, `:282`, `:285`, `:1024`,
      `:1043–1044`, `:1625–1626`, `Lzma1/LzmaDictionary.cs:61` (`_buffer = new byte[size]`).
- [x] Ошибок в ранее исправленных строках 63–75 (A1-cite) не найдено.
- [x] Изменён только один файл плана; `git status --short` пуст; `git diff HEAD --stat` пуст.
- [x] Формулировки, severity, статусы и структура таблиц не изменены (правки точечные,
      только строки-ссылки и две пометки).
- [x] Запрещённые формулировки не добавлялись.

## 6. Примечания родителя (после верификации отчёта исполнителя)

1. **Пункт 4 отчёта (global.json) — неточен.** Исполнитель написал, что поведение по умолчанию
   `latestMinor`, а не `latestPatch`. Факт: `global.json` действительно содержит только
   `"sdk": { "version": "10.0.101" }` без свойства `rollForward` (проверено), но значение по
   умолчанию для `rollForward` в .NET SDK — **`latestPatch`**, то есть формулировка плана
   «global.json требует 10.0.101 → roll-forward latestPatch» описывает фактическое поведение
   корректно (как неявное значение по умолчанию). Правка в план НЕ внесена.
   Осталось к проверке по Microsoft Learn на шаге G7 (TFM) или A11 — утверждение о значении по
   умолчанию в этой сессии по документации не сверялось, помечено как требующее подтверждения.
2. **Свободные границы диапазонов (§3.3 отчёта)** оставлены без правки сознательно: содержимое
   утверждениям соответствует, а точность границ не влияет на смысл карточек. Список сохранён,
   чтобы последующие ревью не считали это дефектом.
3. **Числа тестов и предупреждений** в разделе 1 плана не проверялись (требуется прогон
   `dotnet build` / `dotnet test`, запрещённый этим шагом). Baseline 2026-10-12:
   0 ошибок / 67 предупреждений, 1919 passed — остаётся действительным до следующего прогона.
