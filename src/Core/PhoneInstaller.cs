using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Wp81Signer.Core
{
    /// <summary>Что ответил инструмент Microsoft.</summary>
    public sealed class ToolAnswer
    {
        public ToolAnswer(int code, string error)
        {
            Code = code;
            // Первая строка — «Error: текст», дальше бывает справка по командам.
            Error = Regex.Replace(error.Trim(), @"^Error:\s*", "");
        }

        public int Code { get; }
        public string Error { get; }
        public bool Success => Code == 0 && Error.Length == 0;
    }

    public sealed class InstallResult
    {
        public bool Success { get; internal set; }

        /// <summary>Приложение уже стояло и обновилось, его данные на месте.</summary>
        public bool Updated { get; internal set; }

        /// <summary>Что случилось и что делать, понятными словами.</summary>
        public string Problem { get; internal set; } = "";

        /// <summary>Ответ телефона как есть.</summary>
        public string Answer { get; internal set; } = "";

        /// <summary>Обновить не вышло, но можно удалить приложение вместе с данными и поставить заново.</summary>
        public bool CanReinstall { get; internal set; }
    }

    /// <summary>
    /// Ставит приложения на телефон по кабелю. Саму связь держит AppDeployCmd из инструментов Windows Phone 8.1.
    /// Подпись для этого не нужна: он распаковывает пакет, готовит его под телефон и собирает заново уже без подписи.
    /// </summary>
    public sealed class PhoneInstaller
    {
        readonly Func<string, ToolAnswer> run;

        public PhoneInstaller(string tool) : this(arguments => Run(tool, arguments)) { }

        internal PhoneInstaller(Func<string, ToolAnswer> run)
        {
            this.run = run;
        }

        /// <summary>Находит AppDeployCmd. Если инструментов Windows Phone 8.1 нет, возвращает null.</summary>
        public static string? FindTool()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string path = Path.Combine(programs, "Microsoft SDKs", "Windows Phone", "v8.1", "Tools", "AppDeploy", "AppDeployCmd.exe");
            return File.Exists(path) ? path : null;
        }

        /// <param name="reinstall">Удалить прежнее приложение вместе с данными. Без этого оно обновляется.</param>
        public InstallResult Install(AppPackage app, bool reinstall)
        {
            // Инструмент кладёт рядом с пакетом свои файлы и ищет зависимости во всех вложенных папках,
            // поэтому работает он в отдельной папке, а не там, где лежит приложение.
            string folder = Path.Combine(Path.GetTempPath(), "wp81-" + Path.GetRandomFileName().Substring(0, 8));
            Directory.CreateDirectory(folder);
            try
            {
                string file = Prepare(app, folder);
                if (!reinstall)
                {
                    ToolAnswer update = Send("/update", file);
                    if (update.Success) return new InstallResult { Success = true, Updated = true };
                    if (update.Error.IndexOf("application is not installed.", StringComparison.OrdinalIgnoreCase) < 0) return Explain(update, true);
                }
                ToolAnswer install = Send("/install", file);
                return install.Success ? new InstallResult { Success = true } : Explain(install, false);
            }
            finally
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { } // Остатки во временной папке не мешают.
                catch (UnauthorizedAccessException) { }
            }
        }

        // Ответы нужны на одном языке, иначе их не узнать.
        ToolAnswer Send(string command, string file) => run($"{command} \"{file}\" /targetdevice:de /language en-US");

        static string Prepare(AppPackage app, string folder)
        {
            string file = Path.Combine(folder, Path.GetFileName(folder) + Path.GetExtension(app.Path));
            if (app.ChangedFiles > 0)
            {
                // Пакет, который правили вручную, инструмент не распакует: в нём неверные контрольные суммы.
                using (SigningCertificate certificate = Certificates.CreateFor(app.Publisher)) Signer.Sign(app.Path, file, certificate);
            }
            else
            {
                File.Copy(app.Path, file);
                File.SetAttributes(file, FileAttributes.Normal);
            }

            string source = Path.GetDirectoryName(Path.GetFullPath(app.Path))!, dependencies = Path.Combine(source, "Dependencies");
            if (app.Dependencies.Count == 0) return file;
            IEnumerable<string> near = Directory.Exists(dependencies) ? Directory.GetFiles(dependencies, "*.appx", SearchOption.AllDirectories) : new string[0];
            foreach (string candidate in near.Concat(Directory.GetFiles(source, "*.appx")))
            {
                if (!AppPackage.IsDependency(candidate, app.Dependencies)) continue;
                Directory.CreateDirectory(Path.Combine(folder, "Dependencies"));
                File.Copy(candidate, Path.Combine(folder, "Dependencies", Path.GetFileName(candidate)), true);
            }
            return file;
        }

        static InstallResult Explain(ToolAnswer answer, bool updating)
        {
            string text = answer.Error.Split('\n')[0].Trim();
            foreach (Known item in Problems)
            {
                if (text.IndexOf(item.Text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                return new InstallResult { Problem = Lang.T(item.Russian, item.English), Answer = text, CanReinstall = updating && item.InApp };
            }
            return new InstallResult
            {
                Problem = Lang.T("Телефон не принял приложение.", "The phone did not accept the app."),
                Answer = text.Length > 0 ? text : $"0x{answer.Code:X8}",
                CanReinstall = updating,
            };
        }

        /// <summary>Известная ошибка: кусок ответа и что он значит.</summary>
        sealed class Known
        {
            public string Text = "", Russian = "", English = "";

            /// <summary>Дело в самом приложении, а не в связи с телефоном: переустановка может помочь.</summary>
            public bool InApp;
        }

        static readonly Known[] Problems =
        {
            new Known { Text = "no Windows Phone",
                Russian = "Телефон не найден. Подключите его кабелем, включите и разблокируйте экран.",
                English = "No phone found. Connect it with a cable, turn it on and unlock the screen." },
            new Known { Text = "no phone connected",
                Russian = "Телефон не найден. Подключите его кабелем, включите и разблокируйте экран.",
                English = "No phone found. Connect it with a cable, turn it on and unlock the screen." },
            new Known { Text = "multiple Windows Phone",
                Russian = "Подключено несколько телефонов. Оставьте один.",
                English = "Several phones are connected. Leave only one." },
            new Known { Text = "pin locked",
                Russian = "Телефон заблокирован. Разблокируйте экран и попробуйте снова.",
                English = "The phone is locked. Unlock its screen and try again." },
            new Known { Text = "developer locked",
                Russian = "Телефон не разблокирован для разработки, поэтому свои приложения не принимает.",
                English = "The phone is not developer-unlocked, so it does not accept your apps." },
            new Known { Text = "maximum number of developer applications",
                Russian = "На телефоне уже предельное число приложений, поставленных с компьютера. Удалите одно из них.",
                English = "The phone has reached its limit of apps installed from a computer. Remove one of them." },
            new Known { Text = "no application limit has been set",
                Russian = "Разблокировка телефона неполная: не задано, сколько приложений можно ставить. Разблокируйте его заново.",
                English = "The phone is not fully unlocked: its app limit is not set. Unlock it again." },
            new Known { Text = "IpOverUsbSvc",
                Russian = "Не запущена служба связи с телефоном «Windows Phone IP over USB Transport». Перезагрузите компьютер или запустите её вручную.",
                English = "The “Windows Phone IP over USB Transport” service is not running. Restart the computer or start it manually." },
            new Known { Text = "higher than what the device supports",
                Russian = "Приложению нужна более новая система, чем на телефоне.",
                English = "The app needs a newer system than the one on the phone." },
            new Known { Text = "packaging error",
                Russian = "Инструмент Microsoft не ставит файлы с подписью, которой доверяет этот компьютер, например из Магазина. Нужна обычная сборка.",
                English = "Microsoft's tool refuses files whose signature this computer trusts, such as Store packages. Use an ordinary build." },
            new Known { Text = "Fix the Capabilities",
                Russian = "Приложение просит права, которых телефон не даёт. Нужна расширенная разблокировка (interop unlock) или сборка без этих прав.",
                English = "The app asks for capabilities the phone does not allow. It needs an interop unlock or a build without them." },
            new Known { Text = "signature is not valid or the WP manifest",
                Russian = "Телефон не принял подпись или описание приложения. Если файл подписан, поставьте неподписанный.",
                English = "The phone rejected the signature or the app description. If the file is signed, use the unsigned one." },
            new Known { Text = "pending operations",
                Russian = "Телефон занят другой установкой. Подождите минуту и попробуйте снова.",
                English = "The phone is busy with another installation. Wait a minute and try again." },
            new Known { Text = "update or uninstall is running",
                Russian = "Телефон занят другой установкой. Подождите минуту и попробуйте снова.",
                English = "The phone is busy with another installation. Wait a minute and try again." },
            new Known { Text = "optimization failed", InApp = true,
                Russian = "Не удалось подготовить приложение под этот телефон.",
                English = "The app could not be prepared for this phone." },
        };

        static ToolAnswer Run(string tool, string arguments)
        {
            var start = new ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (Process process = Process.Start(start)!)
            {
                // Оба потока читаются одновременно, иначе инструмент может замереть, заполнив один из них.
                Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                Task.WaitAll(output, error);
                return new ToolAnswer(process.ExitCode, error.Result);
            }
        }
    }
}
