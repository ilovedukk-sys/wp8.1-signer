using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Wp81Signer.Core;

namespace Wp81Signer.Tests
{
    /// <summary>Вместо телефона и AppDeployCmd здесь подставные ответы. Тексты в них настоящие, из библиотек Microsoft.</summary>
    public sealed class PhoneInstallerTests : IDisposable
    {
        const string NotInstalled = "Error: The application is not installed.\r\n";
        const int Failed = unchecked((int)0x80131500);

        readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wp81-" + Path.GetRandomFileName())).FullName;
        readonly List<string> calls = new List<string>();
        Action<string> look = file => { };

        public PhoneInstallerTests() => Lang.Russian = true;

        public void Dispose() => Directory.Delete(folder, true);

        [Fact]
        public void Installed_app_is_updated_and_keeps_its_data()
        {
            InstallResult result = Install(Ok);

            Assert.True(result.Success);
            Assert.True(result.Updated);
            Assert.Equal(new[] { "/update" }, calls);
        }

        [Fact]
        public void New_app_is_installed()
        {
            InstallResult result = Install(new ToolAnswer(Failed, NotInstalled), Ok);

            Assert.True(result.Success);
            Assert.False(result.Updated);
            Assert.Equal(new[] { "/update", "/install" }, calls);
        }

        [Fact]
        public void Failed_update_never_erases_data_by_itself()
        {
            InstallResult result = Install(new ToolAnswer(Failed, "Error: Update of the application failed. Either the application is not installed or there are pending installation operations.\r\n"));

            Assert.False(result.Success);
            Assert.True(result.CanReinstall);
            Assert.Equal(new[] { "/update" }, calls);
        }

        [Fact]
        public void Reinstall_happens_only_on_request()
        {
            string source = Samples.Package(folder, Samples.Files());
            Assert.True(Installer(Ok).Install(AppPackage.Open(source), true).Success);
            Assert.Equal(new[] { "/install" }, calls);
        }

        [Theory]
        [InlineData("Deployment failed because no Windows Phone was detected. Make sure a phone is connected and powered on.", "Подключите его кабелем")]
        [InlineData("There is no phone connected.", "Подключите его кабелем")]
        [InlineData("App deployment to the Windows Phone failed because multiple Windows Phone devices were detected. You should only connect one phone.", "несколько телефонов")]
        [InlineData("Failed to connect to device as it is pin locked.", "Разблокируйте экран")]
        [InlineData("Failed to connect to device as it is developer locked. For details on developer unlock, visit http://go.microsoft.com/fwlink/?LinkId=195284.", "не разблокирован для разработки")]
        [InlineData("Windows Phone IP over USB Transport (IpOverUsbSvc) is not running. Retry after starting Windows Phone IP over USB Transport (IpOverUsbSvc) from the services management console.", "служба связи")]
        [InlineData("A packaging error prevented this application from installing.", "подписью")]
        public void Connection_problems_are_explained(string answer, string expected)
        {
            InstallResult result = Install(new ToolAnswer(Failed, "Error: " + answer + "\r\n"));

            Assert.Contains(expected, result.Problem);
            Assert.Equal(answer, result.Answer);
            Assert.False(result.CanReinstall);
        }

        [Fact]
        public void Unknown_answer_is_shown_as_is()
        {
            InstallResult result = Install(new ToolAnswer(Failed, NotInstalled), new ToolAnswer(Failed, "Error: Something new\r\nSyntax: ...\r\n"));

            Assert.False(result.Success);
            Assert.Equal("Something new", result.Answer);
            Assert.False(result.CanReinstall);
            Assert.Equal("0x80131500", Install(new ToolAnswer(Failed, "")).Answer);
        }

        [Fact]
        public void Tool_gets_an_untouched_copy_in_a_clean_folder()
        {
            string source = Samples.Package(folder, Samples.Files());
            byte[]? seen = null;
            string? place = null;
            look = file =>
            {
                seen = File.ReadAllBytes(file);
                place = Path.GetDirectoryName(file);
                Assert.Single(Directory.GetFileSystemEntries(place!));
            };

            Assert.True(Installer(Ok).Install(AppPackage.Open(source), false).Success);

            Assert.Equal(File.ReadAllBytes(source), seen);
            Assert.NotEqual(folder, place);
            Assert.False(Directory.Exists(place));
        }

        [Fact]
        public void Edited_package_is_repaired_first()
        {
            string source = Samples.Repacked(folder, Samples.Files());
            int changed = -1;
            look = file => changed = AppPackage.Open(file).ChangedFiles;

            Assert.True(Installer(Ok).Install(AppPackage.Open(source), false).Success);

            Assert.Equal(0, changed);
        }

        [Fact]
        public void Libraries_for_the_phone_are_found_nearby()
        {
            Dictionary<string, byte[]> files = Samples.Files();
            string manifest = Encoding.UTF8.GetString(files["AppxManifest.xml"]);
            files["AppxManifest.xml"] = Encoding.UTF8.GetBytes(manifest.Replace("<Resources>", "<Dependencies><PackageDependency Name=\"Test.Library\" MinVersion=\"1.0.0.0\" /></Dependencies><Resources>"));
            string source = Samples.Package(folder, files);
            Library("ARM", "arm", "Test.Library");
            Library("x86", "x86", "Test.Library");
            Library("ARM", "arm", "Other.Library");
            File.WriteAllText(Path.Combine(folder, "garbage.appx"), "не пакет");
            string[] found = new string[0];
            look = file => found = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(file)!, "Dependencies")).Select(Path.GetFileName).ToArray()!;

            AppPackage app = AppPackage.Open(source);
            Assert.Equal(new[] { "Test.Library" }, app.Dependencies);
            Assert.True(Installer(Ok).Install(app, false).Success);

            Assert.Equal(new[] { "Test.Library.arm.appx" }, found);
        }

        void Library(string place, string architecture, string name)
        {
            Dictionary<string, byte[]> files = Samples.Files(architecture: architecture);
            files["AppxManifest.xml"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files["AppxManifest.xml"]).Replace("Name=\"Test.App\"", $"Name=\"{name}\""));
            string path = Directory.CreateDirectory(Path.Combine(folder, "Dependencies", place)).FullName;
            File.WriteAllBytes(Path.Combine(path, $"{name}.{architecture}.appx"), Samples.Package(files));
        }

        static ToolAnswer Ok => new ToolAnswer(0, "");

        InstallResult Install(params ToolAnswer[] answers) => Installer(answers).Install(AppPackage.Open(Samples.Package(folder, Samples.Files())), false);

        PhoneInstaller Installer(params ToolAnswer[] answers)
        {
            var queue = new Queue<ToolAnswer>(answers);
            calls.Clear();
            return new PhoneInstaller(arguments =>
            {
                Match parts = Regex.Match(arguments, "^(/\\w+) \"(.+)\" /targetdevice:de /language en-US$");
                Assert.True(parts.Success, arguments);
                Assert.True(File.Exists(parts.Groups[2].Value));
                calls.Add(parts.Groups[1].Value);
                look(parts.Groups[2].Value);
                return queue.Dequeue();
            });
        }
    }
}
