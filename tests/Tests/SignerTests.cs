using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Wp81Signer.Core;

namespace Wp81Signer.Tests
{
    public sealed class SignerTests : IDisposable
    {
        readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wp81-" + Path.GetRandomFileName())).FullName;

        public SignerTests() => Lang.Russian = true;

        public void Dispose() => Directory.Delete(folder, true);

        [Fact]
        public void Signature_of_real_signtool_is_valid()
        {
            AppPackage app = AppPackage.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "signtool.appx"));

            Assert.Equal(SignatureState.Valid, app.Signature);
            Assert.Equal("App1", app.Name);
            Assert.True(app.ForEmulator);
        }

        [Fact]
        public void Resigning_keeps_everything_but_the_signature()
        {
            string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "signtool.appx");
            string target = Sign(source);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(target).Signature);
            using var before = new ZipReader(File.OpenRead(source));
            using var after = new ZipReader(File.OpenRead(target));
            Assert.Equal(before.Items.Select(item => item.Name), after.Items.Select(item => item.Name));
            foreach (ZipItem item in before.Items.Where(item => item.Name != Names.Catalog && item.Name != Names.Signature))
            {
                Assert.Equal(before.Read(item), after.Read(after.Find(item.Name)!));
            }
            // Список программ внутри каталога тот же, что сделал signtool; отличаются только его номер и время.
            Assert.Equal(CatalogEntries(before), CatalogEntries(after));
        }

        static byte[] CatalogEntries(ZipReader zip)
        {
            Cms.TryOpen(zip.Read(zip.Find(Names.Catalog)!), out byte[] list, out _);
            DerNode[] fields = DerNode.Parse(list).Children();
            return Bytes.Join(fields[0].Raw, fields[3].Raw, fields[4].Raw, fields[5].Raw);
        }

        [Fact]
        public void Unsigned_package_gets_signed_and_source_stays_the_same()
        {
            string source = Samples.Package(folder, Samples.Files());
            byte[] before = File.ReadAllBytes(source);
            AppPackage app = AppPackage.Open(source);
            Assert.Equal(SignatureState.None, app.Signature);
            Assert.Equal(0, app.ChangedFiles);
            Assert.Equal("Проверка", app.Name);
            Assert.Equal("#3a6ea5", app.Background);
            Assert.Equal(70000, app.Logo!.Length);
            Assert.False(app.ForEmulator);

            AppPackage signed = AppPackage.Open(Sign(source));

            Assert.Equal(SignatureState.Valid, signed.Signature);
            Assert.Equal(Samples.Publisher, signed.Signer);
            Assert.Equal(before, File.ReadAllBytes(source));
        }

        [Fact]
        public void Package_with_zip64_fields_is_signed()
        {
            string source = Path.Combine(folder, "wide.appx");
            File.WriteAllBytes(source, Samples.Wide(Samples.Package(Samples.Files())));
            Assert.Equal(0, AppPackage.Open(source).ChangedFiles);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(Sign(source)).Signature);
        }

        [Fact]
        public void Missing_descriptors_are_repaired()
        {
            string source = Path.Combine(folder, "marked.appx");
            File.WriteAllBytes(source, Samples.WithFalseMarks(Samples.Package(Samples.Files())));
            Assert.Equal(Samples.Files().Count, AppPackage.Open(source).ChangedFiles);

            string target = Sign(source);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(target).Signature);
            using var zip = new ZipReader(File.OpenRead(target));
            Assert.All(zip.Items, item => Assert.True(item.IsWellFormed));
        }

        [Fact]
        public void Signing_twice_works()
        {
            string once = Sign(Samples.Package(folder, Samples.Files()));
            string twice = Path.Combine(folder, "twice.appx");
            using (SigningCertificate certificate = Certificates.CreateFor(Samples.Publisher)) Signer.Sign(once, twice, certificate);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(twice).Signature);
            using var zip = new ZipReader(File.OpenRead(twice));
            Assert.Single(zip.Items, item => item.Name == Names.Signature);
        }

        [Fact]
        public void Own_certificate_replaces_publisher()
        {
            string source = Samples.Package(folder, Samples.Files());
            string pfx = Samples.Pfx(folder, "CN=Someone Else, O=\"Home, Sweet\"", "пароль");
            string target = Output();
            using (SigningCertificate certificate = Certificates.Open(pfx, "пароль")) Signer.Sign(source, target, certificate);

            AppPackage app = AppPackage.Open(target);
            Assert.Equal(SignatureState.Valid, app.Signature);
            Assert.Equal(app.Signer, app.Publisher);
            Assert.Contains("Someone Else", app.Publisher);
            Assert.Equal("Проверка", app.Name);
        }

        [Theory]
        [InlineData("не подпись издателя", "CN=Developer")]
        [InlineData("CN=Иван Петров", "CN=Иван Петров")]
        [InlineData("CN=A, O=B, C=RU", "CN=A, O=B, C=RU")]
        public void Any_publisher_can_be_signed(string publisher, string expected)
        {
            string target = Sign(Samples.Package(folder, Samples.Files(publisher)));

            AppPackage app = AppPackage.Open(target);
            Assert.Equal(SignatureState.Valid, app.Signature);
            Assert.Equal(expected, app.Publisher);
            Assert.Equal(expected, Certificates.PublisherFor(publisher));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Package_repacked_by_an_ordinary_archiver_is_repaired(bool slashes)
        {
            Dictionary<string, byte[]> files = Samples.Files();
            files["Assets/новая картинка.png"] = Samples.Noise(9, 5000);
            files["LICENSE"] = Encoding.UTF8.GetBytes("text");
            string source = Samples.Repacked(folder, files, slashes);
            Assert.Equal(files.Count, AppPackage.Open(source).ChangedFiles);

            string target = Sign(source);

            AppPackage app = AppPackage.Open(target);
            Assert.Equal(SignatureState.Valid, app.Signature);
            Assert.Equal(0, app.ChangedFiles);
            using var zip = new ZipReader(File.OpenRead(target));
            Assert.DoesNotContain(zip.Items, item => item.IsFolder || item.Name.Contains("\\") || item.Name.Any(letter => letter > 126));
            foreach (KeyValuePair<string, byte[]> file in files)
            {
                Assert.Equal(file.Value, zip.Read(zip.Items.Single(item => Names.InBlockMap(item.Name) == file.Key.Replace('/', '\\'))));
            }
        }

        [Fact]
        public void Package_edited_in_place_is_repaired()
        {
            string source = Path.Combine(folder, "edited.appx");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "signtool.appx"), source);
            using (var zip = System.IO.Compression.ZipFile.Open(source, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("resources.pri")!.Delete();
                using Stream entry = zip.CreateEntry("resources.pri").Open();
                entry.Write(Samples.Noise(5, 100000), 0, 100000);
            }
            AppPackage edited = AppPackage.Open(source);
            Assert.Equal(SignatureState.Broken, edited.Signature);
            // .NET Framework при такой правке портит заголовки и остальных файлов, .NET 10 — нет.
            Assert.NotEqual(0, edited.ChangedFiles);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(Sign(source)).Signature);
        }

        [Fact]
        public void Removed_file_disappears_from_the_block_map()
        {
            string source = Samples.Package(folder, Samples.Files());
            using (var zip = System.IO.Compression.ZipFile.Open(source, System.IO.Compression.ZipArchiveMode.Update)) zip.GetEntry("empty.dat")!.Delete();
            Assert.NotEqual(0, AppPackage.Open(source).ChangedFiles);

            string target = Sign(source);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(target).Signature);
            using var signed = new ZipReader(File.OpenRead(target));
            Assert.DoesNotContain("empty.dat", Encoding.UTF8.GetString(signed.Read(signed.Find(Names.BlockMap)!)));
        }

        [Fact]
        public void Bundle_is_signed_with_everything_inside()
        {
            string source = Samples.Bundle(folder);
            AppPackage before = AppPackage.Open(source);
            Assert.Equal("Проверка", before.Name);
            Assert.False(before.ForEmulator);
            Assert.Equal(0, before.ChangedFiles);

            string pfx = Samples.Pfx(folder, "CN=Someone Else", "");
            string target = Output(".appxbundle");
            using (SigningCertificate certificate = Certificates.Open(pfx, "")) Signer.Sign(source, target, certificate);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(target).Signature);
            byte[] file = File.ReadAllBytes(target);
            using var zip = new ZipReader(File.OpenRead(target));
            XElement packages = Xml.Read(zip.Read(zip.Find(Names.BundleManifest)!)).Root!.Child("Packages")!;
            Assert.Equal(2, packages.Elements().Count());
            foreach (XElement package in packages.Elements())
            {
                string inner = Path.Combine(folder, "inner.appx");
                File.WriteAllBytes(inner, Bytes.Slice(file, int.Parse(package.Text("Offset")), int.Parse(package.Text("Size"))));
                AppPackage app = AppPackage.Open(inner);
                Assert.Equal(SignatureState.Valid, app.Signature);
                Assert.Equal("CN=Someone Else", app.Publisher);
            }
        }

        [Fact]
        public void Hash_follows_the_block_map()
        {
            HashKind sha512 = HashKind.FromUri("http://www.w3.org/2001/04/xmlenc#sha512")!;
            string target = Sign(Samples.Package(folder, Samples.Files(), sha512));

            Assert.Equal(SignatureState.Valid, AppPackage.Open(target).Signature);
        }

        [Fact]
        public void Any_changed_byte_breaks_the_signature()
        {
            string target = Sign(Samples.Package(folder, Samples.Files()));
            byte[] signed = File.ReadAllBytes(target);
            long signature, start, end;
            using (var zip = new ZipReader(File.OpenRead(target)))
            {
                ZipItem item = zip.Find(Names.Signature)!;
                signature = item.Offset;
                start = item.DataOffset;
                end = start + item.PackedSize - 1; // В последнем байте сжатых данных есть биты, которые ничего не значат.
            }
            var random = new Random(1);
            for (int i = 0; i < 400; i++)
            {
                // Половина попаданий — в приложение, половина — в саму подпись. Заголовок подписи (время файла и подобное)
                // не заверен ничем, так устроен формат, поэтому его не трогаем.
                long position = i % 2 == 0 ? random.Next((int)signature) : start + random.Next((int)(end - start));
                byte[] copy = (byte[])signed.Clone();
                copy[position] ^= (byte)(1 << random.Next(8));
                string path = Path.Combine(folder, "changed.appx");
                File.WriteAllBytes(path, copy);
                // Испорченный файл либо не открывается с понятной ошибкой, либо его подпись не признаётся.
                try
                {
                    AppPackage app = AppPackage.Open(path);
                    Assert.NotEqual(SignatureState.Valid, app.Signature);
                }
                catch (SigningException) { }
            }
        }

        [Fact]
        public void Xap_is_recognized()
        {
            AppPackage app = AppPackage.Open(Samples.Xap(folder));
            Assert.True(app.IsXap);
            Assert.False(app.IsProtected);
            Assert.Equal(SignatureState.None, app.Signature);
            Assert.Equal("Игра", app.Name);
            Assert.Equal(50, app.Logo!.Length);

            Assert.True(AppPackage.Open(Samples.Xap(folder, fromStore: true)).IsProtected);
        }

        [Fact]
        public void Xap_is_signed_with_own_certificate()
        {
            string source = Samples.Xap(folder);
            string once = Output(".xap"), twice = Path.Combine(folder, "twice.xap");
            using (SigningCertificate certificate = Certificates.Open(Samples.Pfx(folder, "CN=Компания", "1"), "1"))
            {
                Signer.Sign(source, once, certificate);
                Signer.Sign(once, twice, certificate);
            }

            foreach (string path in new[] { once, twice })
            {
                AppPackage app = AppPackage.Open(path);
                Assert.Equal(SignatureState.Valid, app.Signature);
                Assert.Equal("CN=Компания", app.Signer);
                Assert.Equal("Я", app.Publisher);
                using var before = new ZipReader(File.OpenRead(source));
                using var after = new ZipReader(File.OpenRead(path));
                Assert.Equal(before.Items.Select(item => item.Name), after.Items.Select(item => item.Name));
                foreach (ZipItem item in before.Items.Where(item => !item.IsFolder))
                {
                    byte[] old = before.Read(item), signed = after.Read(after.Find(item.Name)!);
                    // Программы, и только они, получают собственную подпись. Код в них прежний.
                    if (item.Name != "Game.dll") Assert.Equal(old, signed);
                    else Assert.Equal(PeHash(old), PeHash(signed));
                    Assert.Equal(item.Name == "Game.dll", old.Length < signed.Length);
                }
            }
            // При повторе подписи не накапливаются.
            Assert.Equal(new FileInfo(once).Length, new FileInfo(twice).Length);
        }

        static byte[] PeHash(byte[] image)
        {
            using var hash = HashKind.Sha256.Start();
            return PeImage.Hash(image, hash)!;
        }

        [Fact]
        public void Any_changed_byte_breaks_the_signature_of_xap()
        {
            string target = Path.Combine(folder, "signed.xap");
            using (SigningCertificate certificate = Certificates.CreateFor("CN=A")) Signer.Sign(Samples.Xap(folder), target, certificate);
            byte[] signed = File.ReadAllBytes(target);
            int archive;
            using (FileStream file = File.OpenRead(target)) archive = (int)Xap.Read(file, out _);
            string path = Path.Combine(folder, "changed.xap");
            for (int position = 0; position < archive; position++)
            {
                byte[] copy = (byte[])signed.Clone();
                copy[position] ^= 1;
                File.WriteAllBytes(path, copy);
                try { Assert.NotEqual(SignatureState.Valid, AppPackage.Open(path).Signature); }
                catch (SigningException) { }
            }
        }

        [Fact]
        public void Wrong_files_are_explained()
        {
            string text = Path.Combine(folder, "text.appx");
            File.WriteAllText(text, "это не архив");
            Assert.Contains("не приложение", Assert.Throws<SigningException>(() => AppPackage.Open(text)).Message);

            string archive = Samples.Repacked(folder, new Dictionary<string, byte[]> { ["readme.txt"] = new byte[10] });
            Assert.Contains("AppxManifest.xml", Assert.Throws<SigningException>(() => AppPackage.Open(archive)).Message);

            string half = Path.Combine(folder, "half.appx");
            byte[] signed = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "signtool.appx"));
            File.WriteAllBytes(half, signed.Take(signed.Length / 2).ToArray());
            Assert.Throws<SigningException>(() => AppPackage.Open(half));

            // Файл, который не открылся, не остаётся занят.
            foreach (string path in new[] { text, archive, half })
            {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            }
        }

        [Fact]
        public void Names_in_dos_encoding_are_accepted()
        {
            byte[] data = File.ReadAllBytes(Samples.Repacked(folder, new Dictionary<string, byte[]>(Samples.Files()) { ["Assets/QQQ.png"] = Samples.Noise(9, 500) }));
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == 'Q' && data[i + 1] == 'Q' && data[i + 2] == 'Q') new byte[] { 0xE4, 0xAE, 0xE2 }.CopyTo(data, i); // «фот» в кодировке 866.
            }
            string source = Path.Combine(folder, "dos.appx");
            File.WriteAllBytes(source, data);

            Assert.Equal(SignatureState.Valid, AppPackage.Open(Sign(source)).Signature);
        }

        [Fact]
        public void Failed_signing_leaves_no_files()
        {
            string source = Samples.Repacked(folder, new Dictionary<string, byte[]> { ["readme.txt"] = new byte[10] });
            int count = Directory.GetFiles(folder).Length;
            Assert.Throws<SigningException>(() => Sign(source));
            Assert.Equal(count, Directory.GetFiles(folder).Length);
        }

        [Fact]
        public void Wrong_certificates_are_explained()
        {
            Assert.Contains("пароль", Error(() => Certificates.Open(Samples.Pfx(folder, "CN=A", "right"), "wrong")));
            Assert.Contains("истёк", Error(() => Certificates.Open(Samples.Pfx(folder, "CN=A", "", validDays: -1), "")));
            Assert.Contains("не предназначен", Error(() => Certificates.Open(Samples.Pfx(folder, "CN=A", "", usage: "1.3.6.1.5.5.7.3.1"), "")));

            static string Error(Action action) => Assert.ThrowsAny<SigningException>(action).Message;
        }

        string Sign(string source, [CallerMemberName] string test = "")
        {
            string publisher = AppPackage.Open(source).Publisher;
            string target = Output(".appx", test);
            using (SigningCertificate certificate = Certificates.CreateFor(publisher)) Signer.Sign(source, target, certificate);
            return target;
        }

        /// <summary>Куда писать подписанное. Если задана папка WP81SIGNER_OUT, файлы остаются в ней: их проверяют посторонние программы.</summary>
        string Output(string extension = ".appx", [CallerMemberName] string test = "")
        {
            string? keep = Environment.GetEnvironmentVariable("WP81SIGNER_OUT");
            if (keep == null) return Path.Combine(folder, "signed" + extension);
            Directory.CreateDirectory(keep);
            return Path.Combine(keep, $"{test}-{Path.GetRandomFileName().Substring(0, 4)}{extension}");
        }
    }
}
