using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Lzma.Core.SevenZip;
using Lzma.Core.Zip;

namespace Lzma.Ui.Services;

/// <summary>
/// Результат открытия (декодирования) архива: код результата ядра и набор записей.
/// </summary>
public readonly record struct ArchiveOpenOutcome(
    SevenZipArchiveDecodeResult Result,
    SevenZipDecodedEntry[] Entries);

/// <summary>
/// Результат создания архива: код результата ядра и собранные байты архива.
/// </summary>
public readonly record struct ArchiveCreateOutcome(
    SevenZipArchiveWriteResult Result,
    byte[] Archive);

/// <summary>
/// Результат обзора архива по пути (потоковый листинг без распаковки): код результата и записи.
/// </summary>
public readonly record struct ArchiveListOutcome(
    SevenZipArchiveDecodeResult Result,
    SevenZipListedEntry[] Entries);

/// <summary>
/// Результат открытия ZIP-архива: код результата ядра и набор распакованных элементов.
/// </summary>
public readonly record struct ZipOpenOutcome(
    ZipReadResult Result,
    ZipEntry[] Entries);

/// <summary>
/// Результат ПОТОКОВОГО обзора ZIP по пути: код результата и метаданные элементов (без данных).
/// </summary>
public readonly record struct ZipListOutcome(
    ZipReadResult Result,
    ZipStreamEntry[] Entries);

/// <summary>
/// Единый шов операций над 7z-архивом для UI: открытие, извлечение, диагностика
/// (а в дальнейшем — создание, прогресс и т.д.).
/// </summary>
/// <remarks>
/// Назначение шва — изолировать <see cref="ViewModels.MainViewModel"/> от прямых вызовов
/// ядра и фоновой раскладки (<c>Task.Run</c>), чтобы новые возможности (создание архивов,
/// прогресс операций) подключались здесь, не размазываясь по модели представления и не
/// ломая её тесты. Реализация по умолчанию — <see cref="LzmaArchiveService"/>; тесты могут
/// подставлять собственную.
/// </remarks>
public interface IArchiveService
{
  /// <summary>Открывает (декодирует) архив в память с опциональным паролем.</summary>
  Task<ArchiveOpenOutcome> OpenAsync(byte[] bytes, string? password);

  /// <summary>
  /// Открывает архив в память с ЯВНО поднятыми пределами памяти — явный выбор пользователя
  /// (диалог подъёма предела). <see langword="null"/> в пределе означает действующую политику.
  /// Подъём предела снимает соответствующую защиту от неограниченной аллокации по недоверенным
  /// данным для этого значения.
  /// </summary>
  /// <remarks>
  /// Реализация по умолчанию — <see cref="SevenZipArchiveDecodeResult.NotSupported"/> (шов
  /// подключается только в боевой службе), чтобы тестовые подстановки не компилировались молча
  /// с проигнорированными пределами. Боевая служба передаёт оба предела в ядро вместе с паролем.
  /// </remarks>
  Task<ArchiveOpenOutcome> OpenAsync(
      byte[] bytes,
      string? password,
      long? maxCodecBufferBytes,
      long? maxInMemoryFolderUnpackBytes)
      => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

  /// <summary>
  /// Открывает (распаковывает) ZIP-архив в память: разбирает центральный каталог и распаковывает
  /// содержимое методами Store/Deflate с проверкой CRC. ZIP64/шифрование/прочие методы →
  /// <see cref="ZipReadResult.NotSupported"/>. Реализация по умолчанию — <c>NotSupported</c>
  /// (шов подключается только в боевой службе).
  /// </summary>
  Task<ZipOpenOutcome> OpenZipAsync(byte[] bytes)
      => Task.FromResult(new ZipOpenOutcome(ZipReadResult.NotSupported, []));

  /// <summary>
  /// Распаковывает уже прочитанные ZIP-элементы на диск в <paramref name="destination"/> с защитой
  /// путей и откатом при сбое. Реализация по умолчанию — <see cref="ZipExtractResult.IOError"/>
  /// (шов подключается только в боевой службе).
  /// </summary>
  Task<ZipExtractResult> ExtractZipAsync(
      IReadOnlyList<ZipEntry> entries,
      string destination,
      CancellationToken token = default,
      IProgress<string>? currentFile = null)
      => Task.FromResult(ZipExtractResult.IOError);

  /// <summary>
  /// Извлекает всё содержимое архива в указанную папку. Опциональный <paramref name="progress"/>
  /// получает отчёт о ходе извлечения (по folder-ам/файлам ядра).
  /// </summary>
  Task<SevenZipArchiveDecodeResult> ExtractAllAsync(
      byte[] bytes,
      string? password,
      string destination,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default,
      IProgress<string>? currentFile = null);

  /// <summary>
  /// Извлекает ТОЛЬКО выбранные записи in-memory 7z-архива: <paramref name="shouldExtract"/> — предикат
  /// по имени записи (полному пути внутри архива). По умолчанию —
  /// <see cref="SevenZipArchiveDecodeResult.NotSupported"/>.
  /// </summary>
  Task<SevenZipArchiveDecodeResult> ExtractSelectedAsync(
      byte[] bytes,
      string? password,
      string destination,
      Func<string, bool> shouldExtract,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default,
      IProgress<string>? currentFile = null)
      => Task.FromResult(SevenZipArchiveDecodeResult.NotSupported);

  /// <summary>
  /// ПОТОКОВОЕ извлечение выбранных записей 7z по пути (предикат по имени), без загрузки архива в память.
  /// По умолчанию — <see cref="SevenZipArchiveDecodeResult.NotSupported"/>.
  /// </summary>
  Task<SevenZipArchiveDecodeResult> ExtractSelectedArchiveFileAsync(
      string archivePath,
      string destination,
      Func<string, bool> shouldExtract,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default,
      IProgress<string>? currentFile = null,
      string? password = null)
      => Task.FromResult(SevenZipArchiveDecodeResult.NotSupported);

  /// <summary>
  /// ПОТОКОВОЕ извлечение выбранных записей ZIP по пути (предикат по имени), без загрузки архива в память.
  /// По умолчанию — <see cref="ZipExtractResult.IOError"/>.
  /// </summary>
  Task<ZipExtractResult> ExtractSelectedZipFileAsync(
      string archivePath,
      string destination,
      Func<string, bool> shouldExtract,
      CancellationToken token = default,
      IProgress<string>? currentFile = null,
      IProgress<SevenZipProgress>? progress = null,
      string? password = null)
      => Task.FromResult(ZipExtractResult.IOError);

  /// <summary>
  /// Собирает 7z-архив из набора записей выбранным методом сжатия. Возвращает байты архива;
  /// запись на диск — отдельный шаг (<see cref="WriteArchiveAsync"/>). Опциональный
  /// <paramref name="progress"/> получает отчёт о ходе сжатия (по исходным размерам файлов).
  /// </summary>
  Task<ArchiveCreateOutcome> CreateArchiveAsync(
      IReadOnlyList<SevenZipArchiveWriterEntry> entries,
      SevenZipWriterCompressionMethod method,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default);

  /// <summary>
  /// Записывает байты архива в файл. Возвращает <see langword="true"/> при успехе,
  /// <see langword="false"/> при ошибке ввода-вывода.
  /// </summary>
  Task<bool> WriteArchiveAsync(byte[] archive, string path);

  /// <summary>
  /// ПОТОКОВОЕ создание LZMA2-архива прямо в файл <paramref name="destinationPath"/>: данные каждой
  /// записи читаются из <see cref="SevenZipStreamingEntry.OpenRead"/> и сжимаются на лету, не
  /// удерживая файл/архив в памяти (поддержка файлов &gt; 2 ГиБ). Реализация по умолчанию —
  /// <see cref="SevenZipArchiveWriteResult.NotSupported"/> (шов подключается только в боевой службе).
  /// </summary>
  Task<SevenZipArchiveWriteResult> CreateArchiveToFileAsync(
      IReadOnlyList<SevenZipStreamingEntry> entries,
      string destinationPath,
      SevenZipWriterCompressionMethod method,
      int dictionarySize,
      int maxDegreeOfParallelism = 0,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default,
      IProgress<SevenZipCompressionFileProgress>? currentFile = null,
      long volumeSize = 0,
      string? password = null)
      => Task.FromResult(SevenZipArchiveWriteResult.NotSupported);

  /// <summary>
  /// ПОТОКОВОЕ извлечение архива прямо из файла <paramref name="archivePath"/> в
  /// <paramref name="destination"/>, НЕ загружая архив в память (поддержка архивов &gt; 2 ГиБ).
  /// Реализация по умолчанию — <see cref="SevenZipArchiveDecodeResult.NotSupported"/>.
  /// </summary>
  Task<SevenZipArchiveDecodeResult> ExtractArchiveFileAsync(
      string archivePath,
      string destination,
      IProgress<SevenZipProgress>? progress = null,
      CancellationToken token = default,
      IProgress<string>? currentFile = null,
      string? password = null)
      => Task.FromResult(SevenZipArchiveDecodeResult.NotSupported);

  /// <summary>Определяет по заголовку (без распаковки), зашифрован ли архив по пути (в т.ч. первый том).</summary>
  Task<bool> IsArchiveEncryptedAsync(string archivePath) => Task.FromResult(false);

  /// <summary>
  /// ОБЗОР архива по пути <paramref name="archivePath"/>: возвращает листинг содержимого (имена/
  /// каталоги/размеры) БЕЗ распаковки и без загрузки архива в память (для архивов &gt; 2 ГиБ).
  /// Реализация по умолчанию — <see cref="SevenZipArchiveDecodeResult.NotSupported"/>.
  /// </summary>
  Task<ArchiveListOutcome> OpenFromFileAsync(string archivePath)
      => Task.FromResult(new ArchiveListOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

  /// <summary>
  /// Определяет по сигнатуре, является ли файл ZIP-архивом (для маршрутизации потокового открытия
  /// 7z/ZIP). Реализация по умолчанию — <see langword="false"/>.
  /// </summary>
  Task<bool> IsZipFileAsync(string archivePath)
      => Task.FromResult(false);

  /// <summary>
  /// Читает файл целиком в память (для in-memory открытия архивов ≤ 2 ГиБ). <see langword="null"/> —
  /// файл больше 2 ГиБ либо ошибка чтения. По умолчанию — <see langword="null"/>.
  /// </summary>
  Task<byte[]?> ReadFileBytesAsync(string path)
      => Task.FromResult<byte[]?>(null);

  /// <summary>
  /// ПОТОКОВОЕ создание ZIP по пути (Store/Deflate + ZIP64), без удержания архива в памяти.
  /// По умолчанию — <see cref="ZipWriteResult.InvalidData"/> (шов подключается только в боевой службе).
  /// </summary>
  Task<ZipWriteResult> CreateZipToFileAsync(
      IReadOnlyList<ZipStreamingEntry> entries,
      string destinationPath,
      System.IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default,
      System.IProgress<string>? currentFile = null,
      string? password = null)
      => Task.FromResult(ZipWriteResult.InvalidData);

  /// <summary>
  /// Зашифрован ли ZIP по пути (любой член WinZip-AES) — для запроса пароля перед извлечением.
  /// По умолчанию — <see langword="false"/>.
  /// </summary>
  Task<bool> IsZipEncryptedAsync(string archivePath)
      => Task.FromResult(false);

  /// <summary>
  /// ПОТОКОВЫЙ обзор ZIP по пути: читает центральный каталог (имена/каталоги/размеры) БЕЗ загрузки
  /// архива в память (для ZIP &gt; 2 ГиБ и/или ZIP64). По умолчанию — <see cref="ZipReadResult.NotSupported"/>.
  /// </summary>
  Task<ZipListOutcome> OpenZipFromFileAsync(string archivePath)
      => Task.FromResult(new ZipListOutcome(ZipReadResult.NotSupported, []));

  /// <summary>
  /// ПОТОКОВОЕ извлечение ZIP по пути в <paramref name="destination"/> БЕЗ загрузки архива в память
  /// (Store любой размер, Deflate потоком). По умолчанию — <see cref="ZipExtractResult.IOError"/>.
  /// </summary>
  Task<ZipExtractResult> ExtractZipFileAsync(
      string archivePath,
      string destination,
      System.Threading.CancellationToken token = default,
      System.IProgress<string>? currentFile = null,
      System.IProgress<SevenZipProgress>? progress = null,
      string? password = null)
      => Task.FromResult(ZipExtractResult.IOError);

  /// <summary>
  /// Возвращает человекочитаемое описание методов архива (для диагностики при ошибке
  /// открытия) либо пустую строку, если описать не удалось.
  /// </summary>
  Task<string> DescribeMethodsAsync(byte[] bytes, string? password);
}
