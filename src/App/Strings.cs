using static Wp81Signer.Core.Lang;

namespace Wp81Signer
{
    /// <summary>Надписи окна.</summary>
    public static class Strings
    {
        public static string Title => T("ПОДПИСЬ WP 8.1", "WP 8.1 SIGNER");
        public static string Minimize => T("свернуть", "minimize");
        public static string Close => T("закрыть", "close");

        public static string DropHere => T("перетащите сюда", "drop it here");
        public static string ChooseApp => T("выберите приложение", "choose an app");
        public static string ChooseAppHint => T(
            "Файл .appx, .appxbundle или .xap для Windows Phone 8.1. Программа подпишет его копию, сам файл останется прежним.",
            "An .appx, .appxbundle or .xap file for Windows Phone 8.1. A copy will be signed, the file itself stays as it is.");
        public static string ChooseFile => T("выбрать файл", "choose file");
        public static string OtherFile => T("другой файл", "another file");
        public static string NotOpened => T("не открылось", "could not open it");
        public static string FileFilter => T("Приложения Windows Phone", "Windows Phone apps") + "|*.appx;*.appxbundle;*.xap";

        public static string Version(string version) => T($"версия {version}", $"version {version}");
        public static string Publisher(string publisher) => T($"издатель {publisher}", $"publisher {publisher}");

        public static string StateNone => T("Не подписано. Телефон такой файл не поставит.", "Not signed. The phone will not install it.");
        public static string StateValid => T("Уже подписано, подпись в порядке.", "Already signed, the signature is fine.");
        public static string StateExpired(string date) => T($"Срок подписи истёк {date}.", $"The signature expired on {date}.");
        public static string StateBroken => T("Подпись не подходит: файл меняли после неё.", "The signature does not match: the file was changed after signing.");
        public static string StateXap => T(
            "Для своего телефона подпись файлам .xap не нужна: ставьте его как есть программой Application Deployment.",
            "On your own phone .xap files need no signature: install it as it is with Application Deployment.");
        public static string StateProtected => T(
            "Этот .xap скачан из Магазина и защищён от копирования. С компьютера он не поставится, и подпись этого не изменит.",
            "This .xap comes from the Store and is copy-protected. It cannot be installed from a computer, and signing will not change that.");

        public static string WarnEmulator => T("Это сборка для эмулятора. На телефон нужна сборка ARM.", "This build is for the emulator. A phone needs the ARM build.");
        public static string WarnChanged => T("Файлы внутри меняли после сборки. Программа исправит их контрольные суммы.", "Files inside were changed after the build. Their checksums will be corrected.");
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
        public static string SignAgain => T("подписать заново", "sign again");
        public static string SaveFailed => T("В папку с файлом записать нельзя. Выберите другую.", "Cannot write next to the file. Choose another folder.");
        public static string NotSigned(string reason) => T($"Подписать не удалось: {reason}", $"Could not sign: {reason}");
        public static string CheckFailed => T("готовый файл не прошёл проверку подписи.", "the result did not pass the signature check.");

        public static string Done => T("готово", "done");
        public static string DoneHint => T(
            "Подключите телефон кабелем, разблокируйте экран и поставьте этот файл программой Application Deployment.",
            "Connect the phone with a cable, unlock its screen and install this file with Application Deployment.");
        public static string DoneHintXap => T(
            "Файл предназначен для телефонов, подключённых к вашей компании.",
            "The file is meant for phones enrolled with your company.");
        public static string ShowInFolder => T("показать в папке", "show in folder");
        public static string SignAnother => T("подписать другое", "sign another");
    }
}
