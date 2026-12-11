namespace NewDesk.Shell;

/// <summary>Text for hiding programs in Start, the settings password and Start's right-click menu.</summary>
internal static partial class Strings
{
    // ---- Hiding programs in Start (NewDesk's view only; Windows' Start folder is not touched) ----
    public const string StartHideApp = "הסתר מהתחל";
    public const string SetHiddenApps = "תוכנות מוסתרות בהתחל";
    public const string SetHiddenAppsHint = "תוכנה מוסתרת לא מוצגת ברשימת כל האפליקציות, במגירה ובמוצמדים, אבל עדיין נמצאת בחיפוש. שום דבר לא נמחק מתיקיית התחל של Windows. להסתרה: לחיצה ימנית על תוכנה בהתחל ← \"הסתר מהתחל\".";
    public const string SetHiddenAppsNone = "אין תוכנות מוסתרות.";
    public const string SetHiddenAppsShow = "הצג שוב";
    public const string SetHiddenAppsShowAll = "הצג את כולן";

    // ---- Settings password ----
    public const string SetLock = "נעילת ההגדרות";
    public const string SetLockHint = "עם סיסמה, ההגדרות של NewDesk (וגם עריכת השורה והסתרת תוכנות בהתחל) נפתחות רק אחרי הקשת הסיסמה. אחרי הקשה נכונה אין צורך להקיש שוב כל עוד חלון ההגדרות פתוח. כשסוגרים אותו, ההגדרות ננעלות מיד.";
    public const string SetLockOn = "ההגדרות נעולות בסיסמה.";
    public const string SetLockOff = "אין סיסמה: ההגדרות פתוחות לכולם.";
    public const string SetLockSet = "קבע סיסמה...";
    public const string SetLockChange = "שנה סיסמה...";
    public const string SetLockRemove = "בטל את הסיסמה";
    public const string SetLockRemoveConfirm = "לבטל את הסיסמה? ההגדרות ייפתחו בלי לשאול.";
    public const string LockTitle = "ההגדרות נעולות";
    public const string LockPrompt = "הקש את הסיסמה של הגדרות NewDesk:";
    public const string LockWrong = "הסיסמה שגויה. נסה שוב:";
    public const string LockNewTitle = "סיסמה להגדרות";
    public const string LockNewPrompt = "הקש סיסמה חדשה:";
    public const string LockRepeatPrompt = "הקש שוב את הסיסמה החדשה:";
    public const string LockMismatch = "שתי הסיסמאות שהוקשו לא זהות. הסיסמה לא נשמרה.";
    public const string LockSaved = "הסיסמה נשמרה. מעכשיו ההגדרות ייפתחו רק אחרי הקשתה.";

    // ---- Start's right-click menu (like Windows' Win+X menu) ----
    public const string WxApps = "אפליקציות מותקנות";
    public const string WxPower = "אפשרויות צריכת חשמל";
    public const string WxEvents = "מציג האירועים";
    public const string WxSystem = "מערכת";
    public const string WxDevices = "מנהל ההתקנים";
    public const string WxNetwork = "חיבורי רשת";
    public const string WxDisks = "ניהול דיסקים";
    public const string WxComputer = "ניהול המחשב";
    public const string WxTerminal = "מסוף (Terminal)";
    public const string WxTerminalAdmin = "מסוף (מנהל מערכת)";
    public const string WxExplorer = "סייר הקבצים";
    public const string WxSearch = "חיפוש";
    public const string WxRun = "הפעלה...";
    public const string WxShutDownMenu = "כיבוי או התנתקות";
    public const string WxDesktop = "שולחן העבודה";
    public const string WxNewDesk = "NewDesk";
}
