namespace NewDesk.Shell;

/// <summary>Text for the widgets round of December 2026: the board's grid, refresh buttons, exchange rates, the locked website.</summary>
internal static partial class Strings
{
    public const string WidgetRefresh = "רענון עכשיו";

    // ---- The widgets board ----
    public const string WidgetsTidy = "סידור מחדש";
    public const string WidgetsTidyHint = "כל החלקים חוזרים לזרום לפי הסדר (בלי המקומות שאליהם נגררו)";
    public const string WidgetBoardRowsBadge = "{0} עמודות × {1} שורות (מתוך {2} עמודות)";
    public const string WidgetBoardDragHint = "גרירה בתוך הלוח מעבירה את הווידג'ט למקום אחר. גרירה אל שולחן העבודה מוסיפה אותו שם.";

    // ---- Exchange rates ----
    public const string WidgetCurrency = "שערי מטבע";
    public const string CurrencyUsd = "דולר";
    public const string CurrencyEur = "אירו";
    public const string CurrencyGbp = "לירה שטרלינג";
    public const string CurrencyChf = "פרנק שוויצרי";
    public const string CurrencyJpy = "ין יפני";
    public const string CurrencyCad = "דולר קנדי";
    public const string CurrencyAud = "דולר אוסטרלי";
    public const string CurrencyUpdated = "עודכן ב-{0} · {1}";
    public const string CurrencyReading = "קורא את השערים...";
    public const string CurrencyFailed = "לא ניתן לקרוא את השערים כרגע. אפשר לנסות שוב בלחצן הרענון.";
    public const string CurrencyBankOfIsrael = "בנק ישראל";
    public const string CurrencyOpenSource = "שער עולמי";

    // ---- The website widget ----
    public const string WebLockToSite = "הצגת האתר בלבד (בלי מעבר לדפים אחרים)";
    public const string WebLockToSiteHint = "קישור שנלחץ בווידג'ט נפתח בדפדפן שלך, והווידג'ט נשאר על הדף שלו";

}
