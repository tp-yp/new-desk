namespace NewDesk.Shell;

/// <summary>Text for virtual desktops, the volume and brightness indicator, Store startup apps and the clipboard history.</summary>
internal static partial class Strings
{
    // ---- Virtual desktops (called "workspaces" in the text, not to mix them up with the desktop's pages) ----
    public const string VdDefaultName = "מרחב עבודה {0}";
    public const string VdNew = "מרחב עבודה חדש";
    public const string VdNewHint = "מוסיף מרחב עבודה ועובר אליו (גם Win+Ctrl+D)";
    public const string VdClose = "סגור את מרחב העבודה (החלונות שלו עוברים לשכן)";
    public const string VdChipHint = "לחיצה: מעבר למרחב העבודה. לחיצה ימנית: שינוי שם.";
    public const string VdRenameTitle = "שינוי שם למרחב העבודה";
    public const string VdRenamePrompt = "שם חדש:";
    public const string VdMoveTo = "העבר למרחב עבודה";
    public const string VdMoveToNew = "מרחב עבודה חדש";
    public const string VdEverywhere = "הצג בכל מרחבי העבודה";

    public const string DesktopNeededMessage = "כש-NewDesk הוא המעטפת אין שולחן עבודה אחר (של אקספלורר), ולכן שולחן העבודה של NewDesk נשאר פועל. אחרת המסך יהיה שחור.";

    // ---- Taskbar buttons ----
    public const string ItemShowDesktop = "הצג את שולחן העבודה (פס דק בקצה השורה)";
    public const string ItemCloseAll = "סגור את כל החלונות";
    public const string CloseAllConfirm = "לסגור את כל {0} החלונות הפתוחים? תוכנות עם עבודה שלא נשמרה ישאלו אם לשמור.";
    public const string CloseAllNone = "אין חלונות פתוחים.";

    public const string NotifClosePopup = "סגור (ההתראה נשארת בלוח ההתראות)";

    // ---- Volume and brightness indicator ----
    public const string OsdMuteHint = "השתקה / ביטול השתקה";

    // ---- Explorer behind NewDesk ----
    public const string SetShellUwpHost = "הפעל את רכיב האפליקציות של Windows (בלי אקספלורר)";
    public const string SetShellUwpHostHint = "אפליקציות כמו הגדרות, מחשבון, החנות ואבטחת Windows צריכות רכיב שבדרך כלל נמצא בתוך אקספלורר, ובלעדיו הן נתקעות על מסך לבן. ל-Windows יש את הרכיב הזה גם בנפרד, ו-NewDesk מפעיל רק אותו. השינוי חל מהכניסה הבאה.";
    public const string SetShellTools = "כש-NewDesk הוא המעטפת, להשתמש בכלים של:";
    public const string SetShellClipboard = "לוח העתקה (Win+V)";
    public const string SetShellSnip = "צילום מסך (Win+Shift+S ו-PrintScreen)";
    public const string SetShellToolNewDesk = "של NewDesk";
    public const string SetShellToolWindows = "של Windows";

    // ---- Media and battery widgets ----
    public const string WidgetMedia = "מה מתנגן";
    public const string WidgetBattery = "סוללה";
    public const string MediaNothing = "שום דבר לא מתנגן";
    public const string MediaNothingHint = "כשתוכנה תנגן משהו, הוא יופיע כאן";
    public const string MediaPrevious = "הקודם";
    public const string MediaPlayPause = "הפעלה / השהיה";
    public const string MediaNext = "הבא";
    public const string BatteryNone = "אין סוללה במחשב הזה.";
    public const string BatteryLeft = "נשארו בערך {0} שע' ו-{1} דק'";

    // ---- Snipping tool ----
    public const string SnipTitle = "כלי החיתוך של NewDesk";
    public const string SnipModeImage = "תמונה";
    public const string SnipModeText = "טקסט";
    public const string SnipWholeScreen = "כל המסך";
    public const string SnipClose = "סגור";
    public const string SnipHint = "גררו כדי לבחור אזור. Esc לביטול, T למעבר בין תמונה לטקסט.";
    public const string SnipCopy = "העתק";
    public const string SnipSave = "שמור בשם...";
    public const string SnipReadText = "חלץ טקסט";
    public const string SnipDone = "סיום";
    public const string SnipCopied = "התמונה הועתקה";
    public const string SnipReading = "קורא את הטקסט...";
    public const string SnipTextTitle = "הטקסט מהחיתוך";
    public const string SnipTextCopied = "הטקסט הועתק. אפשר לתקן אותו כאן ולהעתיק שוב.";
    public const string SnipNoText = "לא נמצא טקסט באזור שנבחר.";
    public const string SnipLanguages = "השפות ש-Windows יודע לקרוא במחשב הזה: {0}.";
    public const string SnipNoOcr = "ב-Windows של המחשב הזה אין זיהוי טקסט מותקן. אפשר להוסיף אותו בהגדרות Windows > זמן ושפה > שפה ואזור: בוחרים שפה > אפשרויות שפה > זיהוי תווים אופטי (OCR).";
    public const string SetSnip = "כלי החיתוך של NewDesk";
    public const string SetSnipOn = "Win+Shift+S ו-PrintScreen פותחים את כלי החיתוך של NewDesk גם כשאקספלורר פועל";
    public const string SetSnipOnHint = "כש-NewDesk הוא המעטפת הם תמיד פותחים אותו. בכלי אפשר לבחור אזור, להעתיק, לשמור ולחלץ טקסט (Win+Shift+T פותח ישר במצב טקסט).";

    // ---- Startup ----
    public const string SetStartup = "הפעלה עם המחשב";
    public const string SetStartupStore = "הפעל אפליקציות מהחנות שמוגדרות לעלות עם המחשב";
    public const string SetStartupStoreHint = "כש-NewDesk הוא המעטפת, הוא מפעיל במקום אקספלורר את התוכנות הרגילות שמוגדרות לעלות עם המחשב, וגם את האפליקציות מהחנות (כמו וואטסאפ או ספוטיפיי). כאן אפשר לבחור לכל אפליקציה אם היא תעלה. ברירת המחדל היא מה ש-Windows קובע (מנהל המשימות, \"אפליקציות הפעלה\").";
    public const string SetStartupLoading = "קורא את רשימת האפליקציות...";
    public const string SetStartupNone = "לא נמצאו אפליקציות מהחנות שיכולות לעלות עם המחשב.";
    public const string SetStartupWindowsOn = "ב-Windows: פועל";
    public const string SetStartupWindowsOff = "ב-Windows: כבוי";
    public const string SetStartupPolicy = "נקבע על ידי מנהל המערכת";
    public const string SetStartupOnlyShell = "האפליקציות האלה עולות לבד כשאקספלורר הוא המעטפת; ההגדרה כאן חלה כש-NewDesk הוא המעטפת.";

    // ---- Clipboard history ----
    public const string ClipTitle = "לוח העתקה";
    public const string ClipAll = "הכל";
    public const string ClipPinned = "מוצמדים";
    public const string ClipSearch = "חיפוש...";
    public const string ClipMore = "עוד";
    public const string ClipEmpty = "עוד לא הועתק כלום. כל מה שתעתיקו (טקסט, תמונות, צילומי מסך וקבצים) יופיע כאן, וגם יישמר אחרי הפעלה מחדש.";
    public const string ClipOff = "היסטוריית לוח ההעתקה כבויה. אפשר להפעיל אותה בהגדרות של NewDesk.";
    public const string ClipNoPinned = "אין עדיין פריטים מוצמדים. לחצו על סיכה ליד פריט כדי להצמיד אותו: פריט מוצמד נשאר תמיד, עד שתבטלו את ההצמדה. כאן אפשר לגרור אותם כדי לשנות את הסדר.";
    public const string ClipNothingFound = "לא נמצא כלום.";
    public const string ClipImageMissing = "(התמונה כבר לא קיימת)";
    public const string ClipScreenshot = "צילום מסך";
    public const string ClipNow = "עכשיו";
    public const string ClipMinutesAgo = "לפני {0} דק'";
    public const string ClipPin = "הצמד";
    public const string ClipUnpin = "בטל הצמדה";
    public const string ClipDelete = "מחק";
    public const string ClipDragHint = "גררו כדי לשנות את הסדר";
    public const string ClipPaste = "הדבק";
    public const string ClipPastePlain = "הדבק כטקסט בלי עיצוב";
    public const string ClipCopyOnly = "העתק (בלי להדביק)";
    public const string ClipOpenImage = "פתח את התמונה";
    public const string ClipSaveImage = "שמור את התמונה בשם...";
    public const string ClipClear = "נקה את כל מה שלא מוצמד";
    public const string ClipSettings = "הגדרות לוח ההעתקה";

    public const string SetClipboard = "לוח העתקה";
    public const string SetClipboardOn = "שמור היסטוריה של מה שמועתק";
    public const string SetClipboardOnHint = "Win+V פותח את החלונית. ההיסטוריה נשמרת במחשב הזה בלבד ולא נמחקת ביציאה מהמשתמש או בהפעלה מחדש. העתקות שתוכנה מסמנת כפרטיות (כמו סיסמאות ממנהל סיסמאות) לא נשמרות.";
    public const string SetClipboardDays = "כמה זמן לשמור (פריטים מוצמדים נשמרים תמיד)";
    public const string SetClipboardDay = "יום";
    public const string SetClipboardWeek = "שבוע";
    public const string SetClipboardMonth = "חודש";
    public const string SetClipboard3Months = "3 חודשים";
    public const string SetClipboardYear = "שנה";
    public const string SetClipboardForever = "בלי הגבלה";
    public const string SetClipboardImages = "שמור גם תמונות וצילומי מסך";
    public const string SetClipboardScreenshots = "הוסף גם צילומי מסך שנשמרו לתיקיית \"צילומי מסך\"";
    public const string SetClipboardScreenshotsHint = "גם צילום מסך שנשמר רק כקובץ (בלי העתקה) יופיע בהיסטוריה.";
    public const string SetClipboardWinV = "Win+V פותח את לוח ההעתקה של NewDesk גם כשאקספלורר פועל";
    public const string SetClipboardWinVHint = "כש-NewDesk הוא המעטפת, Win+V תמיד פותח את של NewDesk. כשזה כבוי ואקספלורר פועל, Win+V פותח את של Windows.";
    public const string SetClipboardOpen = "פתח את לוח ההעתקה";
    public const string SetClipboardClear = "נקה את כל מה שלא מוצמד";
}
