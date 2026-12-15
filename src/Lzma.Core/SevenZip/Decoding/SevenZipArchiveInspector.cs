namespace Lzma.Core.SevenZip;

/// <summary>
/// Диагностика архива: перечисляет методы (кодеки/фильтры/шифрование), которые в нём
/// используются. Помогает понять, почему архив не распаковывается (какой именно метод
/// или комбинация не поддержаны), не выполняя саму распаковку.
/// </summary>
public static class SevenZipArchiveInspector
{
  /// <summary>
  /// Пытается перечислить методы архива. Возвращает <see langword="true"/>, если заголовок
  /// разобран и методы перечислены; иначе <see langword="false"/> и текст-причину (например,
  /// «заголовок не разобран» — типично для многотомных/обрезанных архивов, неверного пароля или
  /// превышения предела буфера кодека; предел поднимается перегрузкой с
  /// <see cref="SevenZipDecodeOptions"/>).
  /// </summary>
  public static bool TryDescribeMethods(
      ReadOnlySpan<byte> archive,
      string? password,
      out string description)
      => TryDescribeMethods(archive, password, SevenZipDecodeOptions.Default, out description);

  /// <summary>
  /// Пытается перечислить методы архива, принимая настройки декодирования. Возвращает
  /// <see langword="true"/>, если заголовок разобран и методы перечислены; иначе
  /// <see langword="false"/> и текст-причину.
  /// </summary>
  /// <remarks>
  /// <para>
  /// Если легитимный архив возвращает <see langword="false"/> с причиной <c>NotSupported</c>,
  /// поднимите предел явным числом: <see cref="SevenZipDecodeOptions.MaxCodecBufferBytes"/> — для
  /// буфера кодека (словарь LZMA/LZMA2, память модели PPMd), в том числе когда сжат сам заголовок
  /// архива (<c>EncodedHeader</c>). Подъём предела — явный выбор вызывающего: он снимает
  /// соответствующую защиту от неограниченной аллокации по недоверенным данным для этого значения.
  /// </para>
  /// <para>
  /// <paramref name="password"/> и <see cref="SevenZipDecodeOptions.Password"/> не должны быть заданы
  /// одновременно: в этом случае бросается <see cref="ArgumentException"/>. Если пароль передан
  /// параметром, остальные свойства <paramref name="options"/> сохраняются.
  /// </para>
  /// <para>
  /// Перегрузка той же арности, что и трёхпараметрная, но с <c>SevenZipDecodeOptions</c> вместо
  /// <c>string?</c>, НАМЕРЕННО не добавляется: позиционный <c>null</c> (и <c>default</c>) в вызове
  /// существующего метода стал бы неоднозначным (CS0121) и сломал бы компиляцию внешних потребителей.
  /// Поэтому настройки добавлены четвёртым параметром. Тест
  /// <c>TryDescribeMethods_PositionalNullLiteral_StillCompiles</c> фиксирует это в репозитории.
  /// </para>
  /// </remarks>
  public static bool TryDescribeMethods(
      ReadOnlySpan<byte> archive,
      string? password,
      SevenZipDecodeOptions options,
      out string description)
  {
    ArgumentNullException.ThrowIfNull(options);

    SevenZipPassword? sevenZipPassword = null;

    try
    {
      SevenZipDecodeOptions effective = password is null
          ? options
          : SevenZipDecodeOptions.WithPassword(options, sevenZipPassword = SevenZipPassword.FromString(password));

      var reader = new SevenZipArchiveReader();
      SevenZipArchiveReadResult read = reader.Read(archive, effective, out _);

      if (read != SevenZipArchiveReadResult.Ok)
      {
        // m6 follow-up: перечень причин честный и полный. Сам код NotSupported не различает
        // многотомность, неверный пароль и сработавший предел буфера кодека (все приходят как один
        // результат reader.Read), поэтому текст называет все три, а не обещает различение.
        // Предел потребитель может поднять перегрузкой с SevenZipDecodeOptions.
        description = $"заголовок не разобран ({read}) — возможно, многотомный/обрезанный архив, неверный пароль или превышен предел буфера кодека";
        return false;
      }

      SevenZipHeader? header = reader.Header;
      SevenZipUnpackInfo? unpackInfo = header?.StreamsInfo?.UnpackInfo;

      if (unpackInfo is null || unpackInfo.Folders.Length == 0)
      {
        description = "без сжатых данных (пустой архив)";
        return true;
      }

      var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

      foreach (SevenZipFolder folder in unpackInfo.Folders)
        foreach (SevenZipCoderInfo coder in folder.Coders)
          names.Add(MethodName(coder.MethodId));

      description = string.Join(" + ", names);
      return true;
    }
    finally
    {
      sevenZipPassword?.Dispose();
    }
  }

  private static string MethodName(byte[] id)
  {
    if (id is null || id.Length == 0)
      return "?";

    if (SevenZipCoderMethodIds.IsSingleByteMethodId(id, 0x00)) return "Copy";
    if (SevenZipCoderMethodIds.IsSingleByteMethodId(id, 0x21)) return "LZMA2";
    if (Equals(id, 0x03, 0x01, 0x01)) return "LZMA";
    if (Equals(id, 0x03, 0x04, 0x01)) return "PPMd";
    if (SevenZipCoderMethodIds.IsSingleByteMethodId(id, 0x03)) return "Delta";
    if (SevenZipCoderMethodIds.IsBcj2MethodId(id)) return "BCJ2";
    if (SevenZipCoderMethodIds.IsBcjX86MethodId(id)) return "BCJ(x86)";
    if (SevenZipCoderMethodIds.IsBcjArmMethodId(id)) return "BCJ(ARM)";
    if (SevenZipCoderMethodIds.IsBcjArmtMethodId(id)) return "BCJ(ARMT)";
    if (SevenZipCoderMethodIds.IsBcjArm64MethodId(id)) return "BCJ(ARM64)";
    if (SevenZipCoderMethodIds.IsBcjPpcMethodId(id)) return "BCJ(PPC)";
    if (SevenZipCoderMethodIds.IsBcjSparcMethodId(id)) return "BCJ(SPARC)";
    if (SevenZipCoderMethodIds.IsBcjIa64MethodId(id)) return "BCJ(IA64)";
    if (SevenZipCoderMethodIds.IsSwap2MethodId(id)) return "Swap2";
    if (SevenZipCoderMethodIds.IsSwap4MethodId(id)) return "Swap4";
    if (SevenZipCoderMethodIds.IsDeflateMethodId(id)) return "Deflate";
    if (SevenZipCoderMethodIds.IsDeflate64MethodId(id)) return "Deflate64";
    if (SevenZipCoderMethodIds.IsBZip2MethodId(id)) return "BZip2";
    if (SevenZipAesCoder.IsAesMethodId(id)) return "AES-256";
    if (SevenZipGostCoder.IsKuznyechikMethodId(id)) return "ГОСТ-Кузнечик";
    if (SevenZipGostCoder.IsMagmaMethodId(id)) return "ГОСТ-Магма";

    return Convert.ToHexString(id);
  }

  private static bool Equals(byte[] id, params byte[] expected)
      => id.Length == expected.Length && id.AsSpan().SequenceEqual(expected);
}
