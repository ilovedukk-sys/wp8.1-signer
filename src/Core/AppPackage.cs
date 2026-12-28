using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Wp81Signer.Core
{
    public enum SignatureState
    {
        None,
        Valid,
        Expired,
        /// <summary>Подпись есть, но пакет после неё менялся.</summary>
        Broken,
    }

    /// <summary>Что известно о выбранном файле.</summary>
    public sealed class AppPackage
    {
        AppPackage(string path)
        {
            Path = path;
            Name = System.IO.Path.GetFileNameWithoutExtension(path);
        }

        public string Path { get; }
        public string Name { get; private set; }
        public string Version { get; private set; } = "";
        public string Publisher { get; private set; } = "";
        public byte[]? Logo { get; private set; }

        /// <summary>Цвет плитки из манифеста, например «#3a6ea5». Пусто, если плитка прозрачная.</summary>
        public string Background { get; private set; } = "";

        public SignatureState Signature { get; private set; }
        public string Signer { get; private set; } = "";
        public DateTime Expires { get; private set; }

        /// <summary>Общие библиотеки, без которых приложение не запустится: имена их пакетов.</summary>
        public IReadOnlyCollection<string> Dependencies { get; private set; } = new string[0];

        /// <summary>Сколько файлов меняли после сборки. При подписи их хэши будут посчитаны заново.</summary>
        public int ChangedFiles { get; private set; }

        /// <summary>Пакет собран для эмулятора: процессор у телефонов другой.</summary>
        public bool ForEmulator { get; private set; }

        /// <summary>Старый формат .xap: с компьютера он ставится и без подписи.</summary>
        public bool IsXap { get; private set; }

        /// <summary>Скачано из Магазина и зашифровано.</summary>
        public bool IsProtected { get; private set; }

        public static AppPackage Open(string path)
        {
            try
            {
                using (var file = File.OpenRead(path))
                using (var zip = new ZipReader(file))
                {
                    var result = new AppPackage(path);
                    if (Xap.IsXap(zip))
                    {
                        result.ReadXap(zip, zip.Find(Xap.Manifest)!);
                        long length = Xap.Read(file, out byte[]? signature);
                        if (signature != null) result.Judge(signature, true, content => Xap.Matches(file, length, content));
                        return result;
                    }
                    if (zip.Find(Names.BundleManifest) is ZipItem bundle) result.ReadBundle(zip, bundle);
                    else result.ReadManifest(zip);
                    result.ReadSignature(zip);
                    return result;
                }
            }
            catch (InvalidDataException)
            {
                throw new SigningException(Lang.T("Файл повреждён: его содержимое не распаковывается.", "The file is damaged: its contents cannot be unpacked."));
            }
        }

        /// <summary>Лежит ли в файле одна из нужных библиотек, собранная для телефона.</summary>
        internal static bool IsDependency(string path, IReadOnlyCollection<string> names)
        {
            try
            {
                using (var zip = new ZipReader(File.OpenRead(path)))
                {
                    ZipItem? manifest = zip.Find(Names.Manifest);
                    if (manifest == null) return false;
                    XElement? identity = Xml.Read(zip.Read(manifest)).Root.Child("Identity");
                    return names.Contains(identity.Text("Name"), StringComparer.OrdinalIgnoreCase) && !IsEmulator(identity.Text("ProcessorArchitecture"));
                }
            }
            catch (Exception error) when (error is SigningException || error is InvalidDataException || error is IOException)
            {
                return false; // Посторонний файл рядом с приложением.
            }
        }

        void ReadBundle(ZipReader zip, ZipItem manifest)
        {
            XElement? root = Xml.Read(zip.Read(manifest)).Root;
            // В наборе один пакет с самим приложением, остальные — картинки и переводы к нему.
            List<XElement> applications = root.Child("Packages")?.Elements().Where(item => Names.Same(item.Text("Type"), "application")).ToList() ?? new List<XElement>();
            XElement? main = applications.FirstOrDefault(item => !IsEmulator(item.Text("Architecture"))) ?? applications.FirstOrDefault();
            ZipItem? file = zip.Items.FirstOrDefault(item => Names.Same(Names.InBlockMap(item.Name), main.Text("FileName")));
            if (file != null)
            {
                using (var inner = new ZipReader(TempFile.Copy(zip.Open(file))))
                {
                    ReadManifest(inner);
                    CountChanges(inner);
                }
            }
            XElement identity = root.Child("Identity") ?? throw Core.Signer.NoManifest();
            Version = identity.Text("Version");
            Publisher = identity.Text("Publisher");
            ForEmulator = main != null && IsEmulator(main.Text("Architecture"));
        }

        void ReadManifest(ZipReader zip)
        {
            ZipItem manifest = zip.Find(Names.Manifest) ?? throw Core.Signer.NoManifest();
            XElement? root = Xml.Read(zip.Read(manifest)).Root;
            XElement identity = root.Child("Identity") ?? throw Core.Signer.NoManifest();
            Version = identity.Text("Version");
            Publisher = identity.Text("Publisher");
            ForEmulator = IsEmulator(identity.Text("ProcessorArchitecture"));

            Dependencies = root.Child("Dependencies")?.Elements().Select(item => item.Text("Name")).Where(name => name.Length > 0).ToList() ?? new List<string>();

            XElement? visual = root.Child("Applications").Child("Application").Child("VisualElements");
            string shown = root.Child("Properties").Child("DisplayName")?.Value ?? "";
            // Имя бывает ссылкой на перевод в resources.pri. Разбирать его ради заголовка незачем.
            Name = shown.Length > 0 && !shown.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? shown : identity.Text("Name");
            string background = visual.Text("BackgroundColor");
            Background = background.StartsWith("#") ? background : "";
            foreach (string logo in new[] { visual.Text("Square150x150Logo"), visual.Text("Logo"), root.Child("Properties").Child("Logo")?.Value ?? "" })
            {
                if (logo.Length > 0) Logo = Logo ?? FindPicture(zip, logo);
            }
        }

        void ReadXap(ZipReader zip, ZipItem manifest)
        {
            IsXap = true;
            IsProtected = zip.Find("WMAppPRHeader.xml") != null;
            XElement? app = Xml.Read(zip.Read(manifest)).Root.Child("App");
            string title = app.Text("Title");
            if (title.Length > 0 && title[0] != '@') Name = title;
            Version = app.Text("Version");
            Publisher = app.Text("Publisher");
            string? icon = app.Child("IconPath")?.Value;
            if (icon != null && zip.Find(icon.Trim().Replace('\\', '/')) is ZipItem file) Logo = zip.Read(file);
        }

        /// <summary>В манифесте указано «Assets\Logo.png», а лежать может «Assets/Logo.scale-240.png».</summary>
        static byte[]? FindPicture(ZipReader zip, string path)
        {
            string extension = Names.Extension(path);
            if (extension.Length == 0) return null;
            string name = Regex.Escape(path.Substring(0, path.Length - extension.Length - 1).Replace('/', '\\'));
            var pattern = new Regex($@"^{name}(\.[^\\]+)?\.{Regex.Escape(extension)}$", RegexOptions.IgnoreCase);
            ZipItem? best = zip.Items
                .Where(item => pattern.IsMatch(Names.InBlockMap(item.Name)) && item.Name.IndexOf("contrast-", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderByDescending(item => item.Size).FirstOrDefault();
            return best == null ? null : zip.Read(best);
        }

        static bool IsEmulator(string architecture) => Names.Same(architecture, "x86") || Names.Same(architecture, "x64");

        void ReadSignature(ZipReader zip)
        {
            CountChanges(zip);
            ZipItem? file = zip.Find(Names.Signature);
            if (file == null) return;

            byte[] signature = zip.Read(file);
            bool marked = signature.Length >= 4 && Bytes.Same(Bytes.Slice(signature, 0, 4), Digest.Magic);
            Judge(marked ? Bytes.Slice(signature, 4, signature.Length - 4) : signature, false, content => Matches(zip, file, content));
        }

        /// <summary>Решает, годится ли подпись. Владелец сертификата обязан быть издателем приложения везде, кроме .xap.</summary>
        void Judge(byte[] signature, bool anySigner, Func<byte[], bool> matches)
        {
            Signature = SignatureState.Broken;
            bool genuine = Cms.TryOpen(signature, out byte[] content, out X509Certificate2? certificate);
            if (certificate == null) return;
            using (certificate)
            {
                try
                {
                    Signer = certificate.Subject;
                    Expires = certificate.NotAfter;
                }
                catch (CryptographicException)
                {
                    return; // Поля сертификата испорчены.
                }
                if (!genuine || ChangedFiles > 0 || !anySigner && Signer != Publisher || !matches(content)) return;
                Signature = Expires < DateTime.Now ? SignatureState.Expired : SignatureState.Valid;
            }
        }

        /// <summary>Те же ли хэши у пакета, что заверены подписью.</summary>
        static bool Matches(ZipReader zip, ZipItem signature, byte[] content)
        {
            ZipItem? types = zip.Find(Names.ContentTypes), map = zip.Find(Names.BlockMap), catalog = zip.Find(Names.Catalog);
            if (types == null || map == null || zip.Items.Any(item => item.Offset > signature.Offset)) return false;
            byte[] expected = Digest.Unwrap(content, out HashKind hash);

            byte[] contents;
            using (IncrementalHash all = hash.Start())
            {
                zip.CopyRaw(0, signature.Offset, (data, count) => all.AppendData(data, 0, count));
                contents = all.GetHashAndReset();
            }
            // Оглавление подписывалось, когда самой подписи в нём ещё не было.
            byte[] headers = Bytes.Join(zip.Items.Where(item => item != signature).Select(item => item.Header).ToArray());
            byte[] directory = Bytes.Join(headers, EndingWithoutSignature(zip, headers.Length, signature.Offset));
            return Bytes.Same(expected, Digest.Join(hash, contents, hash.Compute(directory), zip.Read(types), zip.Read(map), catalog == null ? null : zip.Read(catalog)));
        }

        static byte[] EndingWithoutSignature(ZipReader zip, long size, long offset)
        {
            if (zip.Ending.Length != 22) return ZipWriter.Ending(zip.Items.Count - 1, size, offset);
            byte[] result = (byte[])zip.Ending.Clone();
            BitConverter.GetBytes((ushort)(zip.Items.Count - 1)).CopyTo(result, 8);
            BitConverter.GetBytes((ushort)(zip.Items.Count - 1)).CopyTo(result, 10);
            BitConverter.GetBytes((uint)size).CopyTo(result, 12);
            BitConverter.GetBytes((uint)offset).CopyTo(result, 16);
            return result;
        }

        void CountChanges(ZipReader zip)
        {
            bool bundle = zip.Find(Names.BundleManifest) != null;
            ZipItem? data = zip.Find(Names.BlockMap);
            var map = new BlockMap(data == null ? null : zip.Read(data));
            foreach (ZipItem item in zip.Items)
            {
                if (item.IsFolder || Names.IsService(item.Name) || bundle && Names.IsPackage(item.Name)) continue;
                if (map.Describes(item, FileScan.Read(zip, item, map.Hash))) map.Keep(item.Name);
                else ChangedFiles++;
            }
            if (map.HasExtra && ChangedFiles == 0) ChangedFiles++;
        }
    }
}
