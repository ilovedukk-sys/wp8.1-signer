using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Wp81Signer.Core;

namespace Wp81Signer.Tests
{
    /// <summary>Небольшие приложения для проверки: такие, как их собирает Visual Studio, и испорченные архиваторами.</summary>
    static class Samples
    {
        public const string Publisher = "CN=Test Publisher";

        public static Dictionary<string, byte[]> Files(string publisher = Publisher, string architecture = "arm") => new Dictionary<string, byte[]>
        {
            ["App.exe"] = Program(1, 150000),
            ["Library.dll"] = Program(2, 1024),
            ["Assets/Logo.png"] = Noise(3, 300),
            ["Assets/StoreLogo.png"] = Noise(6, 200),
            ["Assets/Logo.scale-240.png"] = Noise(4, 70000),
            ["empty.dat"] = new byte[0],
            ["AppxManifest.xml"] = Encoding.UTF8.GetBytes($@"<?xml version=""1.0"" encoding=""utf-8""?>
<Package xmlns=""http://schemas.microsoft.com/appx/2010/manifest"" xmlns:m3=""http://schemas.microsoft.com/appx/2014/manifest"">
  <Identity Name=""Test.App"" Publisher=""{publisher}"" Version=""1.2.3.4"" ProcessorArchitecture=""{architecture}"" />
  <Properties><DisplayName>Проверка</DisplayName><PublisherDisplayName>Test</PublisherDisplayName><Logo>Assets\StoreLogo.png</Logo></Properties>
  <Prerequisites><OSMinVersion>6.3.1</OSMinVersion><OSMaxVersionTested>6.3.1</OSMaxVersionTested></Prerequisites>
  <Resources><Resource Language=""ru-RU"" /></Resources>
  <Applications>
    <Application Id=""App"" Executable=""App.exe"" EntryPoint=""Test.App"">
      <m3:VisualElements DisplayName=""Проверка"" Description=""Проверка"" Square150x150Logo=""Assets\Logo.png"" Square44x44Logo=""Assets\Logo.png"" ForegroundText=""light"" BackgroundColor=""#3a6ea5"" />
    </Application>
  </Applications>
</Package>"),
        };

        /// <summary>Пакет без подписи, но с верной картой блоков.</summary>
        public static string Package(string folder, Dictionary<string, byte[]> files, HashKind? hash = null)
        {
            string path = Path.Combine(folder, "app.appx");
            File.WriteAllBytes(path, Package(files, hash));
            return path;
        }

        public static byte[] Package(Dictionary<string, byte[]> files, HashKind? hash = null)
        {
            var output = new MemoryStream();
            var writer = new ZipWriter(output, HashKind.Sha256);
            byte[] start = Encoding.UTF8.GetBytes($"<BlockMap xmlns=\"http://schemas.microsoft.com/appx/2010/blockmap\" HashMethod=\"{(hash ?? HashKind.Sha256).Uri}\" />");
            var map = new BlockMap(start);
            foreach (KeyValuePair<string, byte[]> file in files)
            {
                writer.Add(file.Key, file.Value, false);
                if (!file.Key.EndsWith(".appx")) map.Add(file.Key, file.Value);
            }
            writer.Add(Names.BlockMap, map.Write(), true);
            writer.Add(Names.ContentTypes, ContentTypes.Complete(null, files.Keys.Append(Names.BlockMap))!, true);
            writer.Finish();
            return output.ToArray();
        }

        /// <summary>Тот же пакет, но размеры и места файлов вынесены в поля ZIP64, как у нового MakeAppx.</summary>
        public static byte[] Wide(byte[] package)
        {
            using (var zip = new ZipReader(new MemoryStream(package)))
            {
                var result = new MemoryStream();
                long directory = zip.Items.Max(item => item.End);
                result.Write(package, 0, (int)directory);
                foreach (ZipItem item in zip.Items)
                {
                    byte[] header = (byte[])item.Header.Clone();
                    foreach (int field in new[] { 20, 24, 42 }) BitConverter.GetBytes(uint.MaxValue).CopyTo(header, field);
                    BitConverter.GetBytes((ushort)28).CopyTo(header, 30);
                    byte[] extra = Bytes.Join(new byte[] { 1, 0, 24, 0 }, BitConverter.GetBytes(item.Size), BitConverter.GetBytes(item.PackedSize), BitConverter.GetBytes(item.Offset));
                    result.Write(header, 0, header.Length);
                    result.Write(extra, 0, extra.Length);
                }
                byte[] ending = ZipWriter.Ending(zip.Items.Count, result.Length - directory, directory);
                result.Write(ending, 0, ending.Length);
                return result.ToArray();
            }
        }

        /// <summary>Тот же пакет, но с пометкой «размеры указаны после данных» у файлов, где их там нет.</summary>
        public static byte[] WithFalseMarks(byte[] package)
        {
            byte[] result = (byte[])package.Clone();
            using (var zip = new ZipReader(new MemoryStream(package)))
            {
                int entry = (int)zip.Items.Max(item => item.End);
                foreach (ZipItem item in zip.Items)
                {
                    result[item.Offset + 6] |= 8;
                    result[entry + 8] |= 8;
                    entry += item.Header.Length;
                }
            }
            return result;
        }

        /// <summary>Набор из приложения и картинок к нему.</summary>
        public static string Bundle(string folder)
        {
            byte[] app = Package(Files());
            byte[] resources = Package(new Dictionary<string, byte[]>
            {
                ["Assets/Logo.scale-140.png"] = Noise(7, 90000),
                ["AppxManifest.xml"] = Encoding.UTF8.GetBytes($@"<?xml version=""1.0"" encoding=""utf-8""?>
<Package xmlns=""http://schemas.microsoft.com/appx/2010/manifest"" xmlns:m2=""http://schemas.microsoft.com/appx/2013/manifest"">
  <Identity Name=""Test.App"" Publisher=""{Publisher}"" Version=""1.2.3.4"" ResourceId=""scale-140"" />
  <Properties><m2:ResourcePackage>true</m2:ResourcePackage><DisplayName>Проверка</DisplayName><PublisherDisplayName>Test</PublisherDisplayName><Logo>Assets\Logo.png</Logo></Properties>
  <Prerequisites><OSMinVersion>6.3.1</OSMinVersion><OSMaxVersionTested>6.3.1</OSMaxVersionTested></Prerequisites>
  <Resources><Resource m2:Scale=""140"" /></Resources>
</Package>"),
            });
            string path = Path.Combine(folder, "app.appxbundle");
            File.WriteAllBytes(path, Package(new Dictionary<string, byte[]>
            {
                ["App_arm.appx"] = app,
                ["App_scale-140.appx"] = resources,
                [Names.BundleManifest] = Encoding.UTF8.GetBytes($@"<?xml version=""1.0"" encoding=""UTF-8""?>
<Bundle xmlns=""http://schemas.microsoft.com/appx/2013/bundle"" SchemaVersion=""1.0"">
  <Identity Name=""Test.App"" Publisher=""{Publisher}"" Version=""1.2.3.4"" />
  <Packages>
    <Package Type=""application"" Version=""1.2.3.4"" Architecture=""arm"" FileName=""App_arm.appx"" Offset=""42"" Size=""{app.Length}""><Resources><Resource Language=""ru-RU"" /></Resources></Package>
    <Package Type=""resource"" Version=""1.2.3.4"" ResourceId=""scale-140"" FileName=""App_scale-140.appx"" Offset=""42"" Size=""{resources.Length}""><Resources><Resource Scale=""140"" /></Resources></Package>
  </Packages>
</Bundle>"),
            }));
            return path;
        }

        /// <summary>То, что получится, если распаковать приложение, поправить и сжать обычным архиватором.</summary>
        public static string Repacked(string folder, Dictionary<string, byte[]> files, bool slashes = true)
        {
            string path = Path.Combine(folder, "app.appx");
            using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
            {
                zip.CreateEntry("Assets/");
                foreach (KeyValuePair<string, byte[]> file in files)
                {
                    using (Stream entry = zip.CreateEntry(slashes ? file.Key : file.Key.Replace('/', '\\')).Open()) entry.Write(file.Value, 0, file.Value.Length);
                }
            }
            return path;
        }

        public static string Xap(string folder, bool fromStore = false)
        {
            string manifest = "<Deployment xmlns=\"http://schemas.microsoft.com/windowsphone/2012/deployment\"><App xmlns=\"\" Title=\"Игра\" Version=\"1.0.0.0\" Publisher=\"Я\"><IconPath IsRelative=\"true\">Icon.png</IconPath></App></Deployment>";
            var files = new Dictionary<string, byte[]> { ["WMAppManifest.xml"] = Encoding.UTF8.GetBytes(manifest), ["AppManifest.xaml"] = Encoding.UTF8.GetBytes("<Deployment />"), ["Icon.png"] = Noise(1, 50), ["Game.dll"] = Program(8, 1000) };
            if (fromStore) files["WMAppPRHeader.xml"] = new byte[1];
            string path = Path.ChangeExtension(Repacked(folder, files), ".xap");
            File.Delete(path);
            File.Move(Path.Combine(folder, "app.appx"), path);
            return path;
        }

        /// <summary>Файл .pfx, который мог бы сделать человек.</summary>
        public static string Pfx(string folder, string subject, string password, int validDays = 100, string usage = "1.3.6.1.5.5.7.3.3")
        {
            using (RSA key = RSA.Create())
            {
                key.KeySize = 2048;
                var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(usage) }, false));
                using (X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-200), DateTimeOffset.UtcNow.AddDays(validDays)))
                {
                    string path = Path.Combine(folder, "my.pfx");
                    File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
                    return path;
                }
            }
        }

        public static byte[] Noise(int seed, int size)
        {
            var result = new byte[size];
            new Random(seed).NextBytes(result);
            return result;
        }

        /// <summary>Файл с заголовком программы: по нему подпись решает, что вносить в список целостности кода.</summary>
        static byte[] Program(int seed, int size)
        {
            byte[] result = Noise(seed, size);
            result[0] = (byte)'M';
            result[1] = (byte)'Z';
            BitConverter.GetBytes(128).CopyTo(result, 0x3C);
            BitConverter.GetBytes(0x00004550).CopyTo(result, 128);
            BitConverter.GetBytes((ushort)0x10B).CopyTo(result, 128 + 24);
            new byte[8].CopyTo(result, 128 + 24 + 128);
            return result;
        }
    }
}
