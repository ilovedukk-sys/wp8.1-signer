using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Wp81Signer.Core
{
    /// <summary>Подписывает пакеты .appx и .appxbundle, а также старые .xap.</summary>
    public static class Signer
    {
        /// <summary>
        /// Пишет подписанную копию. Исходный файл не меняется. Если издатель в пакете не тот, что в сертификате,
        /// он заменяется: иначе система пакет не примет.
        /// </summary>
        public static void Sign(string source, string target, SigningCertificate certificate)
        {
            if (Names.Same(Path.GetFullPath(source), Path.GetFullPath(target))) throw new ArgumentException("source = target");
            string draft = target + ".tmp";
            try
            {
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(draft, FileMode.Create, FileAccess.ReadWrite))
                {
                    var zip = new ZipReader(input);
                    if (Xap.IsXap(zip)) Xap.Sign(zip, output, certificate);
                    else Sign(input, output, certificate);
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(draft, target);
            }
            catch (InvalidDataException)
            {
                throw new SigningException(Lang.T("Файл повреждён: его содержимое не распаковывается.", "The file is damaged: its contents cannot be unpacked."));
            }
            finally
            {
                if (File.Exists(draft)) File.Delete(draft);
            }
        }

        static void Sign(Stream source, Stream target, SigningCertificate certificate)
        {
            using (var zip = new ZipReader(source))
            {
                ZipItem? bundle = zip.Find(Names.BundleManifest);
                ZipItem manifest = bundle ?? zip.Find(Names.Manifest) ?? throw NoManifest();
                ZipItem? oldMap = zip.Find(Names.BlockMap);
                var map = new BlockMap(oldMap == null ? null : zip.Read(oldMap));
                var writer = new ZipWriter(target, map.Hash);
                var names = new List<string>();
                var programs = new List<FileScan>();
                var nested = new Dictionary<string, KeyValuePair<long, long>>(StringComparer.OrdinalIgnoreCase);

                // Манифест набора пишется последним: в нём указано, где лежит каждый пакет.
                foreach (ZipItem item in zip.Items.Where(item => !item.IsFolder && !Names.IsService(item.Name)).OrderBy(item => item == bundle))
                {
                    string name = Names.InZip(item.Name);
                    names.Add(name);
                    if (bundle != null && Names.IsPackage(name))
                    {
                        using (Stream inner = TempFile.Copy(zip.Open(item)))
                        using (Stream signed = TempFile.Create())
                        {
                            Sign(inner, signed, certificate);
                            signed.Position = 0;
                            nested[Names.InBlockMap(name)] = new KeyValuePair<long, long>(writer.Add(name, signed, false), signed.Length);
                        }
                        continue;
                    }

                    FileScan scan = FileScan.Read(zip, item, map.Hash);
                    if (scan.ImageSha1 != null && scan.ImageHash != null) programs.Add(scan);
                    byte[]? changed = item == manifest ? UpdateManifest(zip.Read(item), certificate.Subject, bundle != null, nested) : null;
                    if (changed != null)
                    {
                        writer.Add(name, changed, false);
                        map.Add(name, changed);
                    }
                    else if (map.Describes(item, scan))
                    {
                        writer.Copy(zip, item);
                        map.Keep(name);
                    }
                    else
                    {
                        using (Stream data = TempFile.Copy(zip.Open(item))) writer.Add(name, data, false);
                        map.Add(name, scan);
                    }
                }

                byte[] mapData;
                if (oldMap != null && !map.Changed && !map.HasExtra)
                {
                    mapData = zip.Read(oldMap);
                    writer.Copy(zip, oldMap);
                }
                else
                {
                    mapData = map.Write();
                    writer.Add(Names.BlockMap, mapData, true);
                }

                names.Add(Names.BlockMap);
                names.Add(Names.Signature);
                if (programs.Count > 0) names.Add(Names.Catalog);
                ZipItem? oldTypes = zip.Find(Names.ContentTypes);
                byte[]? typesData = oldTypes == null ? null : zip.Read(oldTypes);
                byte[]? newTypes = ContentTypes.Complete(typesData, names);
                if (newTypes == null) writer.Copy(zip, oldTypes!);
                else writer.Add(Names.ContentTypes, typesData = newTypes, true);

                byte[]? catalog = programs.Count > 0 ? Catalog.Create(programs, certificate, map.Hash) : null;
                if (catalog != null) writer.Add(Names.Catalog, catalog, true);

                byte[] digest = Digest.Join(map.Hash, writer.Hash.GetHashAndReset(), map.Hash.Compute(writer.Directory()), typesData!, mapData, catalog);
                byte[] signature = Cms.Sign(Cms.IndirectData, Digest.Wrap(digest, map.Hash, bundle != null), certificate, map.Hash);
                writer.Add(Names.Signature, Bytes.Join(Digest.Magic, signature), true);
                writer.Finish();
            }
        }

        /// <summary>Меняет в манифесте издателя, а в манифесте набора ещё и положение пакетов. Если менять нечего, возвращает null.</summary>
        static byte[]? UpdateManifest(byte[] data, string publisher, bool bundle, Dictionary<string, KeyValuePair<long, long>> nested)
        {
            XDocument document = Xml.Read(data);
            XElement identity = document.Root.Child("Identity") ?? throw NoManifest();
            bool changed = identity.Text("Publisher") != publisher;
            identity.SetAttributeValue("Publisher", publisher);
            if (bundle)
            {
                foreach (XElement package in document.Root.Child("Packages")?.Elements() ?? Enumerable.Empty<XElement>())
                {
                    if (!nested.TryGetValue(package.Text("FileName"), out KeyValuePair<long, long> place))
                    {
                        throw new SigningException(Lang.T($"В наборе не хватает файла {package.Text("FileName")}.", $"The bundle is missing {package.Text("FileName")}."));
                    }
                    changed |= package.Text("Offset") != place.Key.ToString() || package.Text("Size") != place.Value.ToString();
                    package.SetAttributeValue("Offset", place.Key);
                    package.SetAttributeValue("Size", place.Value);
                }
            }
            return changed ? Xml.Write(document) : null;
        }

        internal static SigningException NoManifest() => new SigningException(Lang.T("Это не приложение Windows Phone: внутри нет описания (AppxManifest.xml).", "This is not a Windows Phone app: there is no AppxManifest.xml inside."));
    }

    /// <summary>То, что заверяет подпись: пять хэшей, по одному на каждую часть пакета.</summary>
    static class Digest
    {
        public static readonly byte[] Magic = Encoding.ASCII.GetBytes("PKCX");
        const string SipInfo = "1.3.6.1.4.1.311.2.1.30";
        static readonly Guid PackageType = new Guid("0AC5DF4B-CE07-4DE2-B76E-23C839A09FD1");
        static readonly Guid BundleType = new Guid("0F5F58B3-AADE-4B9A-A434-95742D92ECEB");

        public static byte[] Join(HashKind hash, byte[] contents, byte[] directory, byte[] types, byte[] map, byte[]? catalog)
        {
            var result = new List<byte[]>
            {
                Encoding.ASCII.GetBytes("APPX"),
                Encoding.ASCII.GetBytes("AXPC"), contents,
                Encoding.ASCII.GetBytes("AXCD"), directory,
                Encoding.ASCII.GetBytes("AXCT"), hash.Compute(types),
                Encoding.ASCII.GetBytes("AXBM"), hash.Compute(map),
            };
            if (catalog != null)
            {
                result.Add(Encoding.ASCII.GetBytes("AXCI"));
                result.Add(hash.Compute(catalog));
            }
            return Bytes.Join(result.ToArray());
        }

        public static byte[] Wrap(byte[] digest, HashKind hash, bool bundle) => Wrap(digest, hash, 0x01010000, bundle ? BundleType : PackageType);

        /// <summary>Хэш вместе с указанием, каким модулем Windows его проверять.</summary>
        public static byte[] Wrap(byte[] digest, HashKind hash, int version, Guid fileType)
        {
            byte[] zero = Der.Integer(0);
            byte[] type = Der.Sequence(Der.Oid(SipInfo), Der.Sequence(Der.Integer(version), Der.Octets(fileType.ToByteArray()), zero, zero, zero, zero, zero));
            return Der.Sequence(type, Der.Sequence(Cms.HashAlgorithm(hash), Der.Octets(digest)));
        }

        public static byte[] Unwrap(byte[] content, out HashKind hash)
        {
            DerNode body = DerNode.Parse(content)[1];
            hash = HashKind.FromOid(body[0][0].Raw);
            return body[1].Value;
        }
    }

    /// <summary>Временный файл, который исчезает, когда его закроют.</summary>
    static class TempFile
    {
        public static Stream Create() =>
            new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);

        public static Stream Copy(Stream data)
        {
            Stream result = Create();
            using (data) data.CopyTo(result);
            result.Position = 0;
            return result;
        }
    }
}
