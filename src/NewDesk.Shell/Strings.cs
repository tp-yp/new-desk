namespace NewDesk.Shell;

/// <summary>User-facing text (Hebrew). Kept in one place for later localization.</summary>
internal static class Strings
{
    public const string AppName = "NewDesk";
    public const string MenuTaskManager = "מנהל המשימות";
    public const string MenuSettings = "הגדרות Windows";
    public const string WindowNew = "פתח חלון חדש של התוכנה";
    public const string WindowMinimize = "מזער";
    public const string WindowRestore = "שחזר";
    public const string WindowMaximize = "הגדל";
    public const string WindowClose = "סגור חלון";
    public const string WindowCloseAll = "סגור את כל החלונות";
    public const string Pin = "הצמד לשורת המשימות";
    public const string Unpin = "בטל הצמדה משורת המשימות";
    public const string JumpPinned = "מוצמדים";
    public const string JumpRecent = "אחרונים";
    public const string JumpFrequent = "תכופים";
    public const string JumpTasks = "משימות";
    public const string NetworkConnected = "{0}: מחובר";
    public const string NetworkNone = "אין חיבור לרשת";
    public const string HotkeyHint = "מקש חירום: {0} מחזיר את Windows וסוגר.";
    public const string HotkeyMissing = "אף אחד ממקשי החירום לא נרשם (תוכנות אחרות תופסות אותם). הפריט \"החזר את Windows וצא\" בתפריט של כפתור ההתחלה (לחיצה ימנית) עדיין עובד.";
    public const string RestoreButton = "החזר את Windows וצא";
    public const string CrashButton = "בדיקה: קריסה מדומה";
    public const string CrashConfirm = "התוכנה תיסגר בכוח, כדי לבדוק שהשומר מחזיר את שורת המשימות ומפעיל אותה מחדש. להמשיך?";
    public const string SafeModeMessage = "מצב בטוח: Shift היה לחוץ בהפעלה, ולכן NewDesk לא שינה כלום ונסגר.";
    public const string NoWatchdogMessage = "לא נמצא תהליך השומר (NewDesk.Watchdog.exe) ליד התוכנה, ולכן NewDesk לא מסתיר את שורת המשימות ונסגר.";
}
