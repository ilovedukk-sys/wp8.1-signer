using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Wp81Signer.Core;

namespace Wp81Signer
{
    public partial class MainWindow : Window
    {
        const string ArrowGlyph = "M45,0 V70 M10,38 L45,73 L80,38 M0,100 H90";
        const string AppGlyph = "M0,0 H36 V36 H0 Z M54,0 H90 V36 H54 Z M0,54 H36 V90 H0 Z M54,54 H90 V90 H54 Z";
        const string DoneGlyph = "M0,45 L35,80 L100,0";

        readonly DispatcherTimer passwordPause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        AppPackage? app;
        string? certificatePath;
        SigningCertificate? certificate;
        string shownFile = "";
        bool busy;

        /// <summary>Открыт выбор сертификата. Обычно он не нужен: по кабелю приложения ставятся и без подписи.</summary>
        bool signing;

        public MainWindow(string? file)
        {
            InitializeComponent();
            // На маленьком экране с крупным масштабом окно сжимается, а кнопки остаются на виду: прокручивается то, что над ними.
            MaxWidth = SystemParameters.WorkArea.Width;
            MaxHeight = SystemParameters.WorkArea.Height;
            SizeChangedEventHandler fit = (sender, e) => AppRow.MaxHeight = Math.Max(0, Page.ActualHeight - AppButtons.ActualHeight - AppButtons.Margin.Top);
            Page.SizeChanged += fit;
            AppButtons.SizeChanged += fit;
            passwordPause.Tick += async (sender, e) =>
            {
                passwordPause.Stop();
                await TryCertificate(false);
            };
            ShowChoice(Strings.ChooseApp, Strings.ChooseAppHint);
            SetTile("Accent", ArrowGlyph, null, Strings.DropHere);
            Loaded += async (sender, e) =>
            {
                Focus(); // Чтобы Enter сразу нажимал главную кнопку.
                if (file != null) await Open(file);
            };
            Closed += (sender, e) => certificate?.Dispose();
        }

        bool UsesOwn => app?.IsXap == true || OwnOption.IsChecked == true;

        // Выбор файла

        async void OnChoose(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = Strings.FileFilter };
            if (dialog.ShowDialog(this) == true) await Open(dialog.FileName);
        }

        void OnTileClick(object sender, MouseButtonEventArgs e)
        {
            if (!busy && ChoosePanel.Visibility == Visibility.Visible) OnChoose(sender, e);
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            bool fits = !busy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = fits ? DragDropEffects.Copy : DragDropEffects.None;
            DropFrame.Visibility = fits ? Visibility.Visible : Visibility.Hidden;
            e.Handled = true;
        }

        void OnDragLeave(object sender, DragEventArgs e) => DropFrame.Visibility = Visibility.Hidden;

        async void OnDrop(object sender, DragEventArgs e)
        {
            DropFrame.Visibility = Visibility.Hidden;
            string? file = (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault();
            if (busy || file == null) return;
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if ((extension == ".pfx" || extension == ".p12") && AppPanel.Visibility == Visibility.Visible && !app!.IsProtected)
            {
                signing = true;
                OwnOption.IsChecked = true;
                ShowApp();
                await SetCertificate(file);
            }
            else await Open(file);
        }

        async Task Open(string path)
        {
            AppPackage? opened = null;
            string? error = await Run(() => opened = AppPackage.Open(path));
            if (error != null)
            {
                app = null;
                ShowChoice(Strings.NotOpened, error);
                await FlipTo(() => SetTile("Accent", ArrowGlyph, null, Strings.DropHere));
                return;
            }

            app = opened!;
            AppName.Text = app.Name;
            AppVersion.Text = Strings.Version(app.Version);
            AppPublisher.Text = Strings.Publisher(app.Publisher);
            AppPublisher.ToolTip = app.Publisher;
            signing = false;
            ShowApp();
            ShowPanel(AppPanel);
            FocusOn(InstallButton);
            await FlipTo(() => SetTile("Accent", AppGlyph, app, app.Name));
        }

        /// <summary>Показывает либо само приложение, либо выбор сертификата для него.</summary>
        void ShowApp()
        {
            bool xap = app?.IsXap == true, usable = app != null && !app.IsProtected;
            AppState.Text = app == null ? "" : app.IsProtected ? Strings.StateProtected : signing && !xap ? Strings.WhySign : StateText(app);
            Show(AppState, !(signing && xap));
            // Для .xap годится только свой сертификат: самодельному телефон не поверит.
            Show(CertificatePanel, signing);
            Show(AutoOption, !xap);
            Show(OwnOption, !xap);
            Show(OwnPanel, UsesOwn);
            CertificateButton.Content = xap ? Strings.CertificateChoosePfx : Strings.CertificateChoose;
            OwnPanel.Margin = new Thickness(xap ? 0 : 32, xap ? 0 : 12, 0, 0);

            Show(InstallButton, usable && !signing && !app!.ForEmulator);
            Show(SignButton, usable);
            Show(OtherButton, !signing);
            Show(CancelButton, signing);
            InstallButton.IsDefault = !signing;
            SignButton.IsDefault = signing;
            SignButton.Style = (Style)FindResource(signing ? "Primary" : typeof(Button));
            ShowError(null);
            ShowWarnings();
        }

        static string StateText(AppPackage app)
        {
            switch (app.Signature)
            {
                case SignatureState.Valid: return Strings.StateValid;
                case SignatureState.Expired: return Strings.StateExpired(app.Expires.ToString("d"));
                case SignatureState.Broken: return Strings.StateBroken;
                default: return Strings.StateNone;
            }
        }

        void ShowWarnings()
        {
            var warnings = new List<string>();
            if (signing && app?.IsXap == true) warnings.Add(Strings.WarnXap);
            else if (app != null && !app.IsXap)
            {
                if (app.ForEmulator) warnings.Add(Strings.WarnEmulator);
                if (app.ChangedFiles > 0) warnings.Add(Strings.WarnChanged);
                string? publisher = !signing ? null : UsesOwn ? certificate?.Subject : Certificates.PublisherFor(app.Publisher);
                if (publisher != null && publisher != app.Publisher) warnings.Add(Strings.WarnPublisher(publisher));
            }
            AppWarning.Text = string.Join("\n", warnings);
            Show(AppWarning, warnings.Count > 0);
        }

        // Сертификат

        void OnCertificateKind(object sender, RoutedEventArgs e)
        {
            if (IsInitialized) ShowApp();
        }

        async void OnChooseCertificate(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = Strings.CertificateFilter };
            if (dialog.ShowDialog(this) == true) await SetCertificate(dialog.FileName);
        }

        async Task SetCertificate(string path)
        {
            certificatePath = path;
            CertificateFile.Text = Path.GetFileName(path);
            CertificateFile.ToolTip = path;
            if (!await TryCertificate(false)) Password.Focus();
        }

        void OnPassword(object sender, RoutedEventArgs e)
        {
            Show(PasswordHint, Password.Password.Length == 0);
            passwordPause.Stop();
            passwordPause.Start();
        }

        /// <summary>Открывает свой сертификат. О неверном пароле говорит, только если <paramref name="strict"/>: иначе его, возможно, ещё вводят.</summary>
        async Task<bool> TryCertificate(bool strict)
        {
            passwordPause.Stop();
            certificate?.Dispose();
            certificate = null;
            Show(CertificateInfo, false);
            ShowError(null);
            string? path = certificatePath;
            string password = Password.Password;
            if (path == null)
            {
                if (strict) ShowError(Strings.CertificateMissing);
                return false;
            }

            SigningCertificate? opened = null;
            Exception? error = null;
            await Task.Run(() =>
            {
                try { opened = Certificates.Open(path, password); }
                catch (Exception problem) { error = problem; }
            });
            if (path != certificatePath || password != Password.Password)
            {
                // Пока файл открывался, выбрали другой или дописали пароль.
                opened?.Dispose();
                return false;
            }
            if (error != null && (strict || !(error is WrongPasswordException))) ShowError(error.Message);
            certificate = opened;
            CertificateInfo.Text = opened?.Subject ?? "";
            Show(CertificateInfo, opened != null);
            ShowWarnings();
            return opened != null;
        }

        // Установка

        async void OnInstall(object sender, RoutedEventArgs e) => await Install(false);

        async void OnReinstall(object sender, RoutedEventArgs e) => await Install(true);

        async Task Install(bool again)
        {
            if (busy || app == null) return;
            ShowError(null);
            string? tool = PhoneInstaller.FindTool();
            if (tool == null)
            {
                ShowError(Strings.NoTools);
                Show(ToolsButton, true);
                return;
            }

            AppPackage source = app;
            InstallResult? result = null;
            Show(AppProgress, true);
            string? error = await Run(() => result = new PhoneInstaller(tool).Install(source, again));
            Show(AppProgress, false);
            if (error != null)
            {
                ShowError(error);
                return;
            }
            if (!result!.Success)
            {
                ShowError(result.Problem);
                AppAnswer.Text = Strings.PhoneAnswer(result.Answer);
                Show(AppAnswer, true);
                Show(ReinstallPanel, result.CanReinstall);
                return;
            }
            DoneTitle.Text = result.Updated ? Strings.Updated : Strings.Installed;
            DoneHint.Text = result.Updated ? Strings.UpdatedHint(source.Name) : Strings.InstalledHint(source.Name);
            await ShowDone(source, null);
        }

        void OnToolsHelp(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Strings.NoToolsLink) { UseShellExecute = true });

        // Подпись

        void OnCancel(object sender, RoutedEventArgs e)
        {
            signing = false;
            ShowApp();
        }

        async void OnSign(object sender, RoutedEventArgs e)
        {
            if (busy || app == null) return;
            if (!signing)
            {
                signing = true;
                ShowApp();
                return;
            }
            if (UsesOwn && !await TryCertificate(true)) return;
            ShowError(null);

            AppPackage source = app;
            string name = Path.GetFileNameWithoutExtension(source.Path) + "-signed" + Path.GetExtension(source.Path);
            string target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source.Path)), name);
            bool denied = false;
            string? error = await Run(() => denied = !Sign(source, target));
            if (error == null && denied)
            {
                ShowError(Strings.SaveFailed);
                var dialog = new SaveFileDialog { FileName = name, Filter = Path.GetExtension(name) + "|*" + Path.GetExtension(name) };
                if (dialog.ShowDialog(this) != true) return;
                target = dialog.FileName;
                error = await Run(() => denied = !Sign(source, target));
                if (error == null && denied) return;
            }
            if (error != null)
            {
                ShowError(Strings.NotSigned(error));
                return;
            }

            DoneTitle.Text = Strings.Done;
            DoneHint.Text = source.IsXap ? Strings.DoneHintXap : Strings.DoneHint;
            await ShowDone(source, target);
        }

        /// <param name="file">Файл, который появился на компьютере, если он есть.</param>
        async Task ShowDone(AppPackage source, string? file)
        {
            shownFile = file ?? "";
            DoneFile.Text = Path.GetFileName(shownFile);
            DoneFolder.Text = file == null ? "" : Path.GetDirectoryName(file);
            foreach (UIElement item in new UIElement[] { DoneFile, DoneFolder, FolderButton }) Show(item, file != null);
            FolderButton.IsDefault = file != null;
            AnotherButton.IsDefault = file == null;
            AnotherButton.Style = (Style)FindResource(file == null ? "Primary" : typeof(Button));
            ShowPanel(DonePanel);
            FocusOn(file == null ? AnotherButton : FolderButton);
            await FlipTo(() => SetTile("Success", DoneGlyph, null, source.Name));
        }

        /// <summary>Подписывает и сразу проверяет результат. Возвращает false, если в эту папку нельзя писать.</summary>
        bool Sign(AppPackage source, string target)
        {
            SigningCertificate signer = certificateForSigning ?? Certificates.CreateFor(source.Publisher);
            try
            {
                Signer.Sign(source.Path, target, signer);
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            finally
            {
                if (signer != certificateForSigning) signer.Dispose();
            }
            if (AppPackage.Open(target).Signature != SignatureState.Valid) throw new SigningException(Strings.CheckFailed);
            return true;
        }

        SigningCertificate? certificateForSigning;

        /// <summary>Делает долгую работу в стороне от окна. Возвращает текст ошибки или null.</summary>
        async Task<string?> Run(Action work)
        {
            busy = true;
            UIElement? focused = Keyboard.FocusedElement as UIElement;
            Page.IsEnabled = false;
            certificateForSigning = UsesOwn ? certificate : null;
            Dots.Start();
            try
            {
                await Task.Run(work);
                return null;
            }
            catch (Exception error)
            {
                // Из-за одного странного файла окно закрываться не должно.
                return error.Message;
            }
            finally
            {
                Dots.Stop();
                Page.IsEnabled = true;
                // Отключённая кнопка теряет выбор, возвращаем его.
                if (focused?.Focus() != true) Focus();
                busy = false;
            }
        }

        void OnShowInFolder(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"/select,\"{shownFile}\"");

        // Вид

        void ShowChoice(string title, string text)
        {
            ChooseTitle.Text = title;
            ChooseText.Text = text;
            ShowPanel(ChoosePanel);
            if (IsLoaded) FocusOn(ChooseButton);
        }

        void ShowPanel(UIElement panel)
        {
            foreach (UIElement item in new UIElement[] { ChoosePanel, AppPanel, DonePanel }) Show(item, item == panel);
            Tile.Cursor = panel == ChoosePanel ? Cursors.Hand : Cursors.Arrow;
        }

        /// <summary>Тем, кто работает с клавиатуры, сразу подставляет главную кнопку. Остальным рамка вокруг неё ни к чему.</summary>
        static void FocusOn(UIElement button)
        {
            if (InputManager.Current.MostRecentInputDevice is KeyboardDevice && Keyboard.FocusedElement is ButtonBase) button.Focus();
        }

        void ShowError(string? text)
        {
            AppError.Text = text ?? "";
            Show(AppError, text != null);
            foreach (UIElement item in new UIElement[] { AppAnswer, ReinstallPanel, ToolsButton }) Show(item, false);
            if (text != null) AppError.BringIntoView();
        }

        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        void SetTile(string brush, string glyph, AppPackage? package, string name)
        {
            BitmapSource? logo = Decode(package?.Logo);
            Tile.Background = (Brush)FindResource(brush);
            if (logo != null && package!.Background.Length > 0) Tile.Background = Parse(package.Background) ?? Tile.Background;
            Glyph.Data = Geometry.Parse(glyph);
            Show(Glyph, logo == null);
            Logo.Source = logo;
            // Маленький значок растягивать на всю плитку нельзя: останется одна муть.
            Logo.Width = Logo.Height = logo != null && logo.PixelWidth < 150 ? Math.Min(logo.PixelWidth, 120) : 280;
            TileName.Text = name;
        }

        static BitmapSource? Decode(byte[]? picture)
        {
            if (picture == null) return null;
            try
            {
                return BitmapFrame.Create(new MemoryStream(picture), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            catch (Exception error) when (error is NotSupportedException || error is FileFormatException || error is ArgumentException || error is IOException)
            {
                return null;
            }
        }

        static Brush? Parse(string color)
        {
            try { return (Brush)new BrushConverter().ConvertFromInvariantString(color); }
            catch (FormatException) { return null; }
        }

        /// <summary>Переворачивает плитку и на обороте меняет её содержимое.</summary>
        async Task FlipTo(Action change)
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                change();
                return;
            }
            await Turn(1, 0, EasingMode.EaseIn);
            change();
            await Turn(0, 1, EasingMode.EaseOut);
        }

        Task Turn(double from, double to, EasingMode mode)
        {
            var done = new TaskCompletionSource<bool>();
            var turn = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = mode } };
            turn.Completed += (sender, e) => done.TrySetResult(true);
            Flip.BeginAnimation(ScaleTransform.ScaleYProperty, turn);
            return done.Task;
        }

        void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
