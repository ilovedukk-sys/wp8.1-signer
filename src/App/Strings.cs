using static Wp81Signer.Core.Lang;

namespace Wp81Signer
{
    /// <summary>Надписи окна.</summary>
    public static class Strings
    {
        public static string Title => T("УСТАНОВКА WP 8.1", "WP 8.1 INSTALLER");
        public static string Minimize => T("свернуть", "minimize");
        public static string Close => T("закрыть", "close");

        public static string DropHere => T("перетащите сюда", "drop it here");
        public static string ChooseApp => T("выберите приложение", "choose an app");
        public static string ChooseAppHint => T(
            "Файл .appx, .appxbundle или .xap для Windows Phone 8.1. Телефон подключите кабелем и разблокируйте экран.",
            "An .appx, .appxbundle or .xap file for Windows Phone 8.1. Connect the phone with a cable and unlock its screen.");
        public static string ChooseFile => T("выбрать файл", "choose file");
        public static string OtherFile => T("другой файл", "another file");
        public static string NotOpened => T("не открылось", "could not open it");
        public static string FileFilter => T("Приложения Windows Phone", "Windows Phone apps") + "|*.appx;*.appxbundle;*.xap";

        public static string Version(string version) => T($"версия {version}", $"version {version}");
        public static string Publisher(string publisher) => T($"издатель {publisher}", $"publisher {publisher}");

        public static string StateNone => T("Подписи нет. Для установки по кабелю она не нужна.", "Not signed. Installing over a cable does not need a signature.");
        public static string StateValid => T("Подписано, подпись в порядке.", "Signed, the signature is fine.");
        public static string StateExpired(string date) => T($"Подписано, но срок подписи истёк {date}.", $"Signed, but the signature expired on {date}.");
        public static string StateBroken => T("Подпись не подходит: файл меняли после неё.", "The signature does not match: the file was changed after signing.");
        public static string StateProtected => T(
            "Этот .xap скачан из Магазина и защищён от копирования. С компьютера он не поставится.",
            "This .xap comes from the Store and is copy-protected. It cannot be installed from a computer.");

        public static string Install => T("установить", "install");
        public static string Installing => T("Ставлю на телефон. Это может занять пару минут, не отключайте кабель.", "Installing on the phone. This may take a couple of minutes, keep the cable connected.");
        public static string PhoneAnswer(string answer) => T($"Подробности: {answer}", $"Details: {answer}");
        public static string Reinstall => T("удалить и поставить заново", "remove and install again");
        public static string ReinstallHint => T(
            "Можно удалить приложение с телефона и поставить заново. Его данные и настройки сотрутся.",
            "You can remove the app from the phone and install it again. Its data and settings will be erased.");
        public static string NoTools => T(
            "На компьютере нет инструментов Windows Phone 8.1, а связь с телефоном идёт через них. Поставить их нужно один раз.",
            "The Windows Phone 8.1 tools are not on this computer, and they are what talks to the phone. They need to be installed once.");
        public static string NoToolsHelp => T("как поставить", "how to get them");
        public static string NoToolsLink => "https://github.com/ilovedukk-sys/wp8.1-signer#" + T("инструменты-windows-phone-81", "in-english");

        public static string Installed => T("установлено", "installed");
        public static string Updated => T("обновлено", "updated");
        public static string InstalledHint(string name) => T($"Приложение «{name}» на телефоне. Ищите его в списке всех приложений.", $"“{name}” is on the phone. Look for it in the list of all apps.");
        public static string UpdatedHint(string name) => T($"Приложение «{name}» обновлено, его данные сохранились.", $"“{name}” was updated on the phone, the app's data is still there.");

        public static string WarnEmulator => T("Это сборка для эмулятора. На телефон нужна сборка ARM.", "This build is for the emulator. A phone needs the ARM build.");
        public static string WarnChanged => T("Файлы внутри меняли после сборки. Программа исправит их контрольные суммы.", "Files inside were changed after the build. Their checksums will be corrected.");
        public static string WhySign => T(
            "Подпись нужна, если файл будут ставить не по кабелю, а другим способом. Подписанная копия появится рядом с файлом.",
            "A signature is needed if the file is going to be installed in some other way, not over a cable. A signed copy will appear next to the file.");
        public static string WarnXap => T(
            "Подпись .xap нужна, только если компания раздаёт приложение сотрудникам. Телефон, который не доверяет сертификату, может такой файл не поставить.",
            "A .xap needs a signature only when a company gives the app to its employees. A phone that does not trust the certificate may refuse the file.");
        public static string WarnPublisher(string publisher) => T(
            $"Издатель сменится на {publisher}. Для телефона это будет другое приложение: поверх прежнего оно не встанет.",
            $"The publisher will change to {publisher}. The phone will treat it as a different app and will not update the old one.");

        public static string Certificate => T("сертификат", "certificate");
        public static string CertificateAuto => T("создать автоматически", "create automatically");
        public static string CertificateOwn => T("свой файл .pfx", "my own .pfx file");
        public static string CertificateChoose => T("выбрать", "choose");
        public static string CertificateChoosePfx => T("выбрать .pfx", "choose .pfx");
        public static string CertificateFilter => T("Сертификаты с ключом", "Certificates with a key") + "|*.pfx;*.p12";
        public static string CertificateMissing => T("Выберите файл .pfx или вернитесь к автоматическому сертификату.", "Choose a .pfx file or go back to the automatic certificate.");
        public static string Password => T("пароль", "password");

        public static string Sign => T("подписать", "sign");
        public static string Cancel => T("отмена", "cancel");
        public static string SaveFailed => T("В папку с файлом записать нельзя. Выберите другую.", "Cannot write next to the file. Choose another folder.");
        public static string NotSigned(string reason) => T($"Подписать не удалось: {reason}", $"Could not sign: {reason}");
        public static string CheckFailed => T("готовый файл не прошёл проверку подписи.", "the result did not pass the signature check.");

        public static string Done => T("готово", "done");
        public static string DoneHint => T("Исходный файл остался прежним.", "The original file stays as it was.");
        public static string DoneHintXap => T(
            "Файл предназначен для телефонов, подключённых к вашей компании.",
            "The file is meant for phones enrolled with your company.");
        public static string ShowInFolder => T("показать в папке", "show in folder");
        public static string SignAnother => T("другое приложение", "another app");
    }
}
