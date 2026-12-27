using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Wp81Signer.Core
{
    /// <summary>Служебные файлы пакета. Всё остальное в нём — содержимое приложения.</summary>
    static class Names
    {
        public const string Manifest = "AppxManifest.xml";
        public const string BundleManifest = "AppxMetadata/AppxBundleManifest.xml";
        public const string BlockMap = "AppxBlockMap.xml";
        public const string ContentTypes = "[Content_Types].xml";
        public const string Catalog = "AppxMetadata/CodeIntegrity.cat";
        public const string Signature = "AppxSignature.p7x";

        public static bool IsService(string name) => Same(name, BlockMap) || Same(name, ContentTypes) || Same(name, Catalog) || Same(name, Signature);

        public static bool IsPackage(string name) => name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase);

        public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Расширение без точки. Path.GetExtension не подходит: на странных именах он бросает исключение.</summary>
        public static string Extension(string path)
        {
            int dot = path.LastIndexOf('.');
            return dot > path.LastIndexOfAny(new[] { '/', '\\' }) ? path.Substring(dot + 1) : "";
        }

        /// <summary>Имя, как его пишет карта блоков: без кодирования и с обратной чертой.</summary>
        public static string InBlockMap(string zipName) => Uri.UnescapeDataString(zipName).Replace('/', '\\');

        /// <summary>
        /// Имя, как его положено писать в архиве пакета: прямая черта, пробелы и кириллица закодированы.
        /// Обычные архиваторы пишут иначе, и система такой файл не находит.
        /// </summary>
        public static string InZip(string zipName)
        {
            var result = new StringBuilder();
            foreach (byte item in Encoding.UTF8.GetBytes(InBlockMap(zipName).Replace('\\', '/')))
            {
                if (item > 0x20 && item < 0x7F && "%\"<>\\^`{|}[]#?".IndexOf((char)item) < 0) result.Append((char)item);
                else result.Append('%').Append(item.ToString("X2", CultureInfo.InvariantCulture));
            }
            return result.ToString();
        }
    }

    static class Xml
    {
        public static XDocument Read(byte[] data)
        {
            try
            {
                using (var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                {
                    return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                }
            }
            catch (XmlException)
            {
                throw new SigningException(Lang.T("Описание приложения внутри файла повреждено.", "The app description inside the file is damaged."));
            }
        }

        public static byte[] Write(XDocument document)
        {
            var result = new MemoryStream();
            using (var writer = XmlWriter.Create(result, new XmlWriterSettings { Encoding = new UTF8Encoding(false) })) document.Save(writer);
            return result.ToArray();
        }

        public static XElement? Child(this XContainer? parent, string name) => parent?.Elements().FirstOrDefault(item => item.Name.LocalName == name);

        public static string Text(this XElement? element, string attribute) => (string?)element?.Attribute(attribute) ?? "";
    }

    /// <summary>Хэши одного файла пакета.</summary>
    sealed class FileScan
    {
        public const int BlockSize = 65536;

        public long Size { get; private set; }
        public List<byte[]> Blocks { get; } = new List<byte[]>();

        /// <summary>Хэши программы, как их считает Authenticode. Есть только у .dll, .exe и .winmd.</summary>
        public byte[]? ImageSha1 { get; private set; }
        public byte[]? ImageHash { get; private set; }

        public static FileScan Read(ZipReader zip, ZipItem item, HashKind hash)
        {
            var result = new FileScan();
            MemoryStream? image = null;
            var block = new byte[BlockSize];
            uint crc = 0;
            using (Stream data = zip.Open(item))
            {
                while (true)
                {
                    int count = 0;
                    for (int read; count < BlockSize && (read = data.Read(block, count, BlockSize - count)) > 0;) count += read;
                    if (count == 0) break;
                    crc = Crc32.Append(crc, block, count);
                    if (result.Size == 0 && count > 64 && block[0] == 'M' && block[1] == 'Z') image = new MemoryStream();
                    image?.Write(block, 0, count);
                    result.Size += count;
                    result.Blocks.Add(hash.Compute(block, 0, count));
                }
            }
            // Файл испортился при скачивании: подписывать такой нельзя, даже если карту блоков можно пересчитать.
            if (crc != item.Crc || result.Size != item.Size)
            {
                throw new SigningException(Lang.T($"Файл повреждён: не читается {item.Name}. Скачайте его заново.", $"The file is damaged: cannot read {item.Name}. Download it again."));
            }
            if (image != null)
            {
                byte[] bytes = image.ToArray();
                using (IncrementalHash sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1)) result.ImageSha1 = HashImage(bytes, sha1);
                using (IncrementalHash main = hash.Start()) result.ImageHash = HashImage(bytes, main);
            }
            return result;
        }

        /// <summary>Хэш программы без полей, которые меняет её собственная подпись.</summary>
        static byte[]? HashImage(byte[] image, IncrementalHash hash)
        {
            int header = BitConverter.ToInt32(image, 0x3C);
            if (header < 0 || header + 24 + 168 > image.Length || BitConverter.ToUInt32(image, header) != 0x00004550) return null;
            int checksum = header + 24 + 64;
            int security = header + 24 + (BitConverter.ToUInt16(image, header + 24) == 0x20B ? 144 : 128);
            int end = BitConverter.ToInt32(image, security);
            if (end <= security || end > image.Length) end = image.Length;
            hash.AppendData(image, 0, checksum);
            hash.AppendData(image, checksum + 4, security - checksum - 4);
            hash.AppendData(image, security + 8, end - security - 8);
            hash.AppendData(new byte[(8 - end % 8) % 8]);
            return hash.GetHashAndReset();
        }
    }

    /// <summary>AppxBlockMap.xml: хэши всех файлов пакета кусками по 64 КБ.</summary>
    sealed class BlockMap
    {
        static readonly XNamespace Space = "http://schemas.microsoft.com/appx/2010/blockmap";
        readonly Dictionary<string, XElement> old = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        readonly List<XElement> files = new List<XElement>();

        public BlockMap(byte[]? data)
        {
            Hash = HashKind.Sha256;
            if (data == null) return;
            XElement? root = Xml.Read(data).Root;
            Hash = HashKind.FromUri(root.Text("HashMethod")) ?? throw new SigningException(Lang.T("Пакет собран с неизвестным алгоритмом хэша.", "The package uses an unknown hash algorithm."));
            foreach (XElement file in root!.Elements(Space + "File")) old[file.Text("Name")] = file;
        }

        public HashKind Hash { get; }

        /// <summary>Менялось ли что-нибудь по сравнению с прочитанной картой.</summary>
        public bool Changed { get; private set; }

        /// <summary>Верно ли карта описывает файл, который лежит в архиве.</summary>
        public bool Describes(ZipItem item, FileScan scan)
        {
            if (!item.IsWellFormed || item.Name != Names.InZip(item.Name) || !old.TryGetValue(Names.InBlockMap(item.Name), out XElement? file)) return false;
            List<XElement> blocks = file.Elements(Space + "Block").ToList();
            if (file.Text("Size") != Number(scan.Size) || file.Text("LfhSize") != Number(item.DataOffset - item.Offset) || blocks.Count != scan.Blocks.Count) return false;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].Text("Hash") != Convert.ToBase64String(scan.Blocks[i])) return false;
            }
            if (item.Method == 0) return true;
            // У сжатого файла записан размер каждого куска. Обычный архиватор на куски не делит, и сумма не сходится.
            long packed = blocks.Sum(block => long.TryParse(block.Text("Size"), out long size) ? size : 0);
            return packed <= item.PackedSize && item.PackedSize - packed <= 8;
        }

        public void Keep(string zipName) => files.Add(old[Names.InBlockMap(zipName)]);

        /// <summary>Описывает файл заново. Он должен лежать в архиве без сжатия.</summary>
        public void Add(string zipName, FileScan scan)
        {
            Changed = true;
            files.Add(new XElement(Space + "File",
                new XAttribute("Name", Names.InBlockMap(zipName)),
                new XAttribute("Size", scan.Size),
                new XAttribute("LfhSize", 30 + Encoding.UTF8.GetByteCount(zipName)),
                scan.Blocks.Select(block => new XElement(Space + "Block", new XAttribute("Hash", Convert.ToBase64String(block))))));
        }

        public void Add(string zipName, byte[] data)
        {
            Changed = true;
            var blocks = new List<XElement>();
            for (int at = 0; at < data.Length; at += FileScan.BlockSize)
            {
                byte[] hash = Hash.Compute(data, at, Math.Min(FileScan.BlockSize, data.Length - at));
                blocks.Add(new XElement(Space + "Block", new XAttribute("Hash", Convert.ToBase64String(hash))));
            }
            files.Add(new XElement(Space + "File",
                new XAttribute("Name", Names.InBlockMap(zipName)),
                new XAttribute("Size", data.Length),
                new XAttribute("LfhSize", 30 + Encoding.UTF8.GetByteCount(zipName)),
                blocks));
        }

        /// <summary>Остались ли в прежней карте файлы, которых в пакете уже нет.</summary>
        public bool HasExtra => old.Count > files.Count;

        public byte[] Write() => Xml.Write(new XDocument(new XDeclaration("1.0", "UTF-8", "no"),
            new XElement(Space + "BlockMap", new XAttribute("xmlns", Space.NamespaceName), new XAttribute("HashMethod", Hash.Uri), files)));

        static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>[Content_Types].xml: какого типа файлы лежат в пакете.</summary>
    static class ContentTypes
    {
        static readonly XNamespace Space = "http://schemas.openxmlformats.org/package/2006/content-types";
        static readonly Dictionary<string, string> Overrides = new Dictionary<string, string>
        {
            [Names.Manifest] = "application/vnd.ms-appx.manifest+xml",
            [Names.BundleManifest] = "application/vnd.ms-appx.bundlemanifest+xml",
            [Names.BlockMap] = "application/vnd.ms-appx.blockmap+xml",
            [Names.Signature] = "application/vnd.ms-appx.signature",
            [Names.Catalog] = "application/vnd.ms-pkiseccat",
        };
        static readonly Dictionary<string, string> Extensions = new Dictionary<string, string>
        {
            ["appx"] = "application/vnd.ms-appx",
            ["dll"] = "application/x-msdownload",
            ["exe"] = "application/x-msdownload",
            ["png"] = "image/png",
            ["jpg"] = "image/jpeg",
            ["txt"] = "text/plain",
            ["xml"] = "text/xml",
        };

        /// <summary>Дописывает недостающее. Если всё уже есть, возвращает null.</summary>
        public static byte[]? Complete(byte[]? data, IEnumerable<string> names)
        {
            XDocument document = data != null ? Xml.Read(data) : new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(Space + "Types", new XAttribute("xmlns", Space.NamespaceName)));
            XElement root = document.Root!;
            var parts = new HashSet<string>(root.Elements(Space + "Override").Select(item => item.Text("PartName")), StringComparer.OrdinalIgnoreCase);
            var extensions = new HashSet<string>(root.Elements(Space + "Default").Select(item => item.Text("Extension")), StringComparer.OrdinalIgnoreCase);
            bool changed = data == null;
            foreach (string name in names)
            {
                string extension = Names.Extension(name).ToLowerInvariant();
                bool own = Overrides.TryGetValue(name, out string? type);
                // У манифеста тип бывает записан и для всех .xml сразу: переписывать верное не нужно.
                if (parts.Contains("/" + name) || own && root.Elements(Space + "Default").Any(item => Names.Same(item.Text("Extension"), extension) && item.Text("ContentType") == type)) continue;
                if (!own && extensions.Contains(extension)) continue;
                if (own || extension.Length == 0)
                {
                    parts.Add("/" + name);
                    root.Add(new XElement(Space + "Override", new XAttribute("PartName", "/" + name), new XAttribute("ContentType", type ?? "application/octet-stream")));
                }
                else
                {
                    extensions.Add(extension);
                    // Общие правила стоят перед частными.
                    root.AddFirst(new XElement(Space + "Default", new XAttribute("Extension", extension),
                        new XAttribute("ContentType", Extensions.TryGetValue(extension, out string? known) ? known : "application/octet-stream")));
                }
                changed = true;
            }
            return changed ? Xml.Write(document) : null;
        }
    }

    /// <summary>CodeIntegrity.cat: подписанный список хэшей всех программ пакета.</summary>
    static class Catalog
    {
        const string TrustList = "1.3.6.1.4.1.311.10.1";
        static readonly byte[] MemberInfo = Der.Sequence(Der.Oid("1.3.6.1.4.1.311.12.2.3"), Der.Set(new byte[] { 0x80, 0x00 }));

        // Свойство OSAttr = 2:6.2, такое же, как пишет signtool.
        static readonly byte[] Extensions = Der.Explicit0(Der.Sequence(Der.Sequence(Der.Oid("1.3.6.1.4.1.311.12.2.1"), Der.Octets(Der.Sequence(
            Der.Tlv(0x1E, Encoding.BigEndianUnicode.GetBytes("OSAttr")),
            Der.Integer(0x10010001),
            Der.Octets(Encoding.Unicode.GetBytes("2:6.2\0")))))));

        public static byte[] Create(IEnumerable<FileScan> programs, SigningCertificate signer, HashKind hash)
        {
            var entries = new SortedDictionary<byte[], byte[]>(Bytes.Order);
            foreach (FileScan program in programs)
            {
                entries[program.ImageSha1!] = Der.Sequence(Der.Octets(program.ImageSha1!), Der.Set(MemberInfo));
                byte[] indirect = Der.Sequence(
                    Der.Sequence(Der.Oid("1.3.6.1.4.1.311.2.1.15"), Der.Sequence(new byte[] { 0x03, 0x02, 0x05, 0xA0 }, Der.Explicit0(Der.Tlv(0xA2, new byte[] { 0x80, 0x00 })))),
                    Der.Sequence(Cms.HashAlgorithm(hash), Der.Octets(program.ImageHash!)));
                entries[program.ImageHash!] = Der.Sequence(Der.Octets(program.ImageHash!), Der.Set(MemberInfo, Der.Sequence(Der.Oid(Cms.IndirectData), Der.Set(indirect))));
            }
            byte[] list = Der.Sequence(
                Der.Sequence(Der.Oid("1.3.6.1.4.1.311.12.1.1")),
                Der.Octets(Guid.NewGuid().ToByteArray()),
                Der.Time(DateTime.UtcNow),
                Der.Sequence(Der.Oid("1.3.6.1.4.1.311.12.1.3"), Der.Null),
                Der.Sequence(entries.Values.ToArray()),
                Extensions);
            return Cms.Sign(TrustList, list, signer, hash);
        }
    }
}
