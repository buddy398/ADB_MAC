using System.IO.Compression;
using System.Text;

namespace AdbDeck.Services;

/// <summary>
/// APK 안의 AndroidManifest.xml(안드로이드 바이너리 XML)에서 패키지명과 버전만 읽는다.
/// aapt 같은 외부 도구 없이 동작하도록 필요한 부분만 직접 해석한다.
/// </summary>
public sealed record ApkManifest(string Package, string? VersionName, long? VersionCode)
{
    private const int ChunkXml = 0x0003;
    private const int ChunkStringPool = 0x0001;
    private const int ChunkResourceMap = 0x0180;
    private const int ChunkStartElement = 0x0102;

    private const int TypeString = 0x03;
    private const int TypeIntDec = 0x10;
    private const int TypeIntHex = 0x11;

    // 난독화·축소 빌드는 android: 속성 이름을 지우기도 해서 리소스 ID 로도 찾는다.
    private const uint AttrVersionCode = 0x0101021B;
    private const uint AttrVersionName = 0x0101021C;

    /// <summary>읽지 못하면 null (APK 가 아니거나 손상, 다른 프로그램이 쓰는 중).</summary>
    public static ApkManifest? TryRead(string apkPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(apkPath);
            var entry = zip.GetEntry("AndroidManifest.xml");
            if (entry == null || entry.Length > 16 * 1024 * 1024) return null;
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Parse(buffer.ToArray());
        }
        catch
        {
            return null;
        }
    }

    internal static ApkManifest? Parse(byte[] b)
    {
        if (b.Length < 8 || U16(b, 0) != ChunkXml) return null;

        var strings = Array.Empty<string>();
        var resourceIds = Array.Empty<uint>();
        int pos = U16(b, 2);
        while (pos + 8 <= b.Length)
        {
            int type = U16(b, pos);
            int headerSize = U16(b, pos + 2);
            int size = (int)U32(b, pos + 4);
            if (size < 8 || pos + size > b.Length) return null;

            switch (type)
            {
                case ChunkStringPool:
                    strings = ReadStringPool(b, pos, headerSize);
                    break;
                case ChunkResourceMap:
                    resourceIds = new uint[(size - headerSize) / 4];
                    for (int i = 0; i < resourceIds.Length; i++) resourceIds[i] = U32(b, pos + headerSize + i * 4);
                    break;
                case ChunkStartElement:
                    int ext = pos + headerSize;
                    if (Str(strings, U32(b, ext + 4)) == "manifest")
                        return ReadManifestElement(b, ext, strings, resourceIds);
                    break;
            }
            pos += size;
        }
        return null;
    }

    private static ApkManifest? ReadManifestElement(byte[] b, int ext, string[] strings, uint[] resourceIds)
    {
        int attrStart = U16(b, ext + 8);
        int attrSize = U16(b, ext + 10);
        int count = U16(b, ext + 12);

        string? package = null, versionName = null;
        long? versionCode = null;
        for (int i = 0; i < count; i++)
        {
            int a = ext + attrStart + i * attrSize;
            uint nameIndex = U32(b, a + 4);
            string name = Str(strings, nameIndex);
            uint resId = nameIndex < resourceIds.Length ? resourceIds[nameIndex] : 0;
            uint raw = U32(b, a + 8);
            int dataType = b[a + 15];
            uint data = U32(b, a + 16);
            string? text = raw != uint.MaxValue ? Str(strings, raw)
                : dataType == TypeString ? Str(strings, data)
                : null;

            if (name == "package")
            {
                package = text;
            }
            else if (name == "versionName" || resId == AttrVersionName)
            {
                versionName = text;
            }
            else if (name == "versionCode" || resId == AttrVersionCode)
            {
                if (dataType is TypeIntDec or TypeIntHex) versionCode = data;
                else if (long.TryParse(text, out var v)) versionCode = v;
            }
        }

        return string.IsNullOrWhiteSpace(package)
            ? null
            : new ApkManifest(package, string.IsNullOrWhiteSpace(versionName) ? null : versionName, versionCode);
    }

    private static string[] ReadStringPool(byte[] b, int chunk, int headerSize)
    {
        int count = (int)U32(b, chunk + 8);
        bool utf8 = (U32(b, chunk + 16) & 0x100) != 0;
        int stringsStart = (int)U32(b, chunk + 20);

        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            int p = chunk + stringsStart + (int)U32(b, chunk + headerSize + i * 4);
            if (utf8)
            {
                // UTF-16 길이(건너뜀) 다음에 UTF-8 바이트 길이. 각각 1~2바이트.
                if ((b[p++] & 0x80) != 0) p++;
                int len = b[p++];
                if ((len & 0x80) != 0) len = ((len & 0x7F) << 8) | b[p++];
                result[i] = Encoding.UTF8.GetString(b, p, len);
            }
            else
            {
                int len = U16(b, p);
                p += 2;
                if ((len & 0x8000) != 0)
                {
                    len = ((len & 0x7FFF) << 16) | U16(b, p);
                    p += 2;
                }
                result[i] = Encoding.Unicode.GetString(b, p, len * 2);
            }
        }
        return result;
    }

    private static string Str(string[] strings, uint index) => index < strings.Length ? strings[index] : "";
    private static int U16(byte[] b, int p) => b[p] | (b[p + 1] << 8);
    private static uint U32(byte[] b, int p) => (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24));
}
