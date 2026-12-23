namespace NewDesk.Shell;

/// <summary>
/// Text for do not disturb, always on top, the sound output, automatic dark mode, sorting the desktop,
/// taking turns between pictures, launch groups and marking a screen snip.
/// </summary>
internal static partial class Strings
{
    // ---- Always on top ----
    public const string WindowOnTopItem = "תמיד למעלה";
    public const string WindowOnTopRefused = "Windows לא אפשר להשאיר את החלון הזה תמיד למעלה. בדרך כלל זה קורה בתוכנות שפועלות כמנהל מערכת.";

    // ---- Do not disturb ----
    public const string QsDnd = "נא לא להפריע";
    public const string DndUntilTime = "עד {0}";
    public const string DndHour = "לשעה";
    public const string DndMorning = "עד הבוקר ({0})";
    public const string DndNoEnd = "עד שאכבה";
    public const string SetDndFullScreen = "בלי התראות קופצות במסך מלא";
    public const string SetDndFullScreenHint = "כשסרט, משחק או מצגת ממלאים את המסך, התראות לא יקפצו. הן נשמרות ברשימת ההתראות.";

    // ---- Sound output ----
    public const string QsOutputFailed = "Windows לא אפשר לעבור להתקן הזה.";

    // ---- Sorting the desktop ----
    public const string DesktopSort = "מיין לפי";
    public const string DesktopSortName = "שם";
    public const string DesktopSortType = "סוג";
    public const string DesktopSortDate = "תאריך שינוי";
    public const string DesktopSortSize = "גודל";
    public const string DesktopSortUndo = "חזור לסידור הקודם";

    // ---- Pictures that take turns ----
    public const string DesktopTurnPictures = "רקע מתחלף מתיקיית תמונות…";
    public const string DesktopPicturesTitle = "תיקיית תמונות לרקע המתחלף";
    public const string DesktopPicturesNone = "אין תמונות בתיקייה הזאת. צריך לבחור תיקייה שהתמונות נמצאות ישירות בתוכה.";
    public const string DesktopPicturesNext = "התמונה הבאה";
    public const string DesktopPicturesShuffle = "סדר אקראי";
    public const string DesktopPicturesEvery = "החלף תמונה";
    public const string EveryMinute = "כל דקה";
    public const string EveryMinutes = "כל {0} דקות";
    public const string EveryHour = "כל שעה";
    public const string EveryHours = "כל {0} שעות";
    public const string EveryDay = "כל יום";

    // ---- Launch groups ----
    public const string LgTitle = "קבוצות הפעלה";
    public const string LgHint = "קבוצה פותחת בלחיצה אחת כמה תוכנות, תיקיות, קבצים ואתרים. אפשר לנעוץ אותה לשורת המשימות, והיא נמצאת גם בלחיצה ימנית על שולחן העבודה.";
    public const string LgManage = "ניהול הקבוצות…";
    public const string LgNew = "קבוצה חדשה";
    public const string LgNewPrompt = "שם הקבוצה:";
    public const string LgCount = "{0} פריטים";
    public const string LgCountOne = "פריט אחד";
    public const string LgCountNone = "ריקה";
    public const string LgRun = "הפעל";
    public const string LgEdit = "ערוך";
    public const string LgPin = "נעץ לשורה";
    public const string LgUnpin = "הסר מהשורה";
    public const string LgDelete = "מחק";
    public const string LgDeleteConfirm = "למחוק את הקבוצה \"{0}\"? התוכנות והקבצים עצמם לא נמחקים.";
    public const string LgEditTitle = "קבוצת הפעלה";
    public const string LgName = "שם";
    public const string LgItems = "מה נפתח, לפי הסדר";
    public const string LgEmpty = "הקבוצה ריקה. מוסיפים לה פריטים בכפתורים למטה.";
    public const string LgAdd = "הוסף:";
    public const string LgAddProgram = "תוכנה";
    public const string LgAddFile = "קובץ";
    public const string LgAddFolder = "תיקייה";
    public const string LgAddSite = "אתר";
    public const string LgSitePrompt = "כתובת האתר:";
    public const string LgSiteWrong = "זו לא כתובת של אתר. דוגמה לכתובת: www.example.co.il";
    public const string LgRemoveItem = "הסר מהקבוצה";
    public const string LgRunNow = "הפעל עכשיו";
    public const string LgDone = "סיום";
    public const string LgPickTitle = "בחירת תוכנות";
    public const string LgPickHint = "חיפוש לפי שם. אפשר לבחור כמה עם Ctrl.";
    public const string LgPickAdd = "הוסף";

    // ---- Marking a snip ----
    public const string SnipMark = "סימון";
    public const string MarkArrow = "חץ";
    public const string MarkFrame = "מסגרת";
    public const string MarkMarker = "מרקר";
    public const string MarkText = "כיתוב";
    public const string MarkBlur = "טשטוש";
    public const string MarkUndo = "בטל אחרון (Ctrl+Z)";
    public const string MarkColor = "צבע";
    public const string MarkDone = "סיים והעתק";
    public const string MarkCopied = "התמונה המסומנת הועתקה";

    // ---- Automatic dark mode ----
    public const string SetAutoDark = "מצב כהה אוטומטי";
    public const string SetAutoDarkOff = "כבוי";
    public const string SetAutoDarkSunset = "מהשקיעה עד הזריחה";
    public const string SetAutoDarkHours = "לפי שעות";
    public const string SetAutoDarkFrom = "כהה משעה";
    public const string SetAutoDarkTo = "עד שעה";
    public const string SetAutoDarkHint = "Windows ו־NewDesk עוברים יחד. אם מחליפים ידנית באמצע, זה נשאר עד המעבר הבא.";
    public const string SetAutoDarkSun = "היום ב{0}: זריחה {1}, שקיעה {2}. את היישוב בוחרים בהגדרות של לוח הווידג'טים.";
    public const string SetAutoDarkBadTime = "צריך לכתוב שעה, למשל 19:30.";
}
