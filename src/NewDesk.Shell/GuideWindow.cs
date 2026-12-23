using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NewDesk.Shell;

/// <summary>
/// The guide opened from settings' "Instructions" button: the topics down the side, the chosen topic's
/// explanation beside them, in the current look.
/// </summary>
internal sealed class GuideWindow : Window
{
    private readonly ShellTheme _theme = Theme.Current;
    private readonly StackPanel _topics = new() { Margin = new Thickness(12) };
    private readonly StackPanel _text = new() { Margin = new Thickness(28, 22, 28, 28) };
    private readonly ScrollViewer _scroll;
    private readonly List<Border> _buttons = [];

    public GuideWindow()
    {
        Title = Strings.GuideTitle;
        Width = 900;
        Height = 680;
        MinWidth = 620;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = _theme.SolidMenu;
        Foreground = _theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        // The guide is written in Hebrew, so it reads right to left whatever Windows' own language is.
        FlowDirection = FlowDirection.RightToLeft;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var side = new ScrollViewer { Content = _topics, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Width = 240 };
        var sideBox = new Border { Background = _theme.Card, BorderBrush = _theme.MenuBorder, BorderThickness = new Thickness(0, 0, 1, 0), Child = side };
        DockPanel.SetDock(sideBox, Dock.Left);
        _scroll = new ScrollViewer { Content = _text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Wheel.ScrollGently(_scroll);
        Wheel.ScrollGently(side);
        Content = new DockPanel { Children = { sideBox, _scroll } };

        for (var i = 0; i < Guide.Topics.Count; i++)
        {
            var index = i;
            var topic = Guide.Topics[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = topic.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Foreground = _theme.Accent,
            });
            row.Children.Add(new TextBlock { Text = topic.Title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 170 });
            var button = new Border
            {
                Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand,
                CornerRadius = new CornerRadius(_theme.IsMaterial ? 20 : 6), Background = Brushes.Transparent, Child = row,
            };
            button.MouseEnter += (_, _) => { if (_buttons.IndexOf(button) != _shown) button.Background = _theme.Hover; };
            button.MouseLeave += (_, _) => { if (_buttons.IndexOf(button) != _shown) button.Background = Brushes.Transparent; };
            button.MouseLeftButtonUp += (_, _) => Show(index);
            _buttons.Add(button);
            _topics.Children.Add(button);
        }
        Show(0);
    }

    private int _shown = -1;

    /// <summary>Shows one topic (for the screenshots too).</summary>
    internal void Show(int index)
    {
        _shown = index;
        for (var i = 0; i < _buttons.Count; i++)
            _buttons[i].Background = i == index ? (_theme.IsMaterial ? _theme.AccentSoft : _theme.Hover) : Brushes.Transparent;
        var topic = Guide.Topics[index];
        _text.Children.Clear();
        _text.Children.Add(new TextBlock
        {
            Text = topic.Title, FontSize = 26, FontWeight = FontWeights.SemiBold, FontFamily = _theme.HeadingFont,
            Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap,
        });
        _text.Children.Add(new TextBlock { Text = topic.Intro, Foreground = _theme.SubtleText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), FontSize = 14 });
        foreach (var (heading, lines) in topic.Parts)
        {
            _text.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6), TextWrapping = TextWrapping.Wrap });
            var card = new StackPanel();
            foreach (var line in lines)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var dot = new TextBlock { Text = "•", Foreground = _theme.Accent, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
                card.Children.Add(row);
            }
            _text.Children.Add(new Border
            {
                Background = _theme.Card, BorderBrush = _theme.MenuBorder, BorderThickness = new Thickness(1),
                CornerRadius = _theme.CardRadius, Padding = new Thickness(16, 10, 16, 12), Child = card,
            });
        }
        _scroll.ScrollToTop();
    }
}

/// <summary>The guide's text: one topic per part of NewDesk.</summary>
internal static class Guide
{
    internal sealed record Topic(string Glyph, string Title, string Intro, (string Heading, string[] Lines)[] Parts);

    public static readonly IReadOnlyList<Topic> Topics =
    [
        new("", "ברוכים הבאים", "NewDesk מחליף את שורת המשימות, תפריט התחל ושולחן העבודה של Windows במעטפת חדשה שאפשר להתאים לגמרי לטעם שלכם. כל שינוי בהגדרות חל מיד.",
        [
            ("צעדים ראשונים",
            [
                "בחרו סגנון בראש מסך ההגדרות: Windows 11, אנדרואיד או מק. לכל סגנון שורת משימות, תפריט התחל ותפריטים משלו.",
                "בחרו צבעים: בהיר, כהה או לפי Windows, וצבע הדגשה.",
                "לחצו לחיצה ימנית על לחצן התחל לתפריט המהיר: הגדרות, מנהל המשימות, תפריט התחל של Windows והיציאה.",
                "ההגדרות נפתחות גם מתפריט התחל, מגלגל השיניים.",
            ]),
            ("בלי לשבור כלום",
            [
                "NewDesk לא משנה קובצי מערכת ולא מבקש הרשאות מנהל. הוא רק מסתיר את שורת המשימות של Windows ומחזיר אותה ביציאה.",
                "בכל רגע: Ctrl+Alt+Shift+F12 מחזיר את Windows כמו שהיה וסוגר את NewDesk.",
                "החזקת Shift בזמן הפעלה: מצב בטוח, NewDesk לא משנה דבר ונסגר.",
            ]),
        ]),
        new("", "סגנונות ומראה", "שלושה סגנונות, וכל אחד מהם בבהיר או בכהה.",
        [
            ("הסגנונות",
            [
                "Windows 11: שורת משימות במרכז, תפריט התחל עם יישומים מוצמדים, אחרונים וכל היישומים.",
                "אנדרואיד: מגש יישומים עם תיקיות, סמלים עגולים, כפתורים מעוגלים ופינות רכות.",
                "מק: Dock בתחתית ופס עליון עם שעון, תפריטים ומגש המערכת.",
            ]),
            ("שקיפות",
            [
                "לכל סגנון נשמרת שקיפות משלו: מעבר בין סגנונות מחזיר את מה שבחרתם לכל אחד.",
                "רמת השקיפות נבחרת באחוזים. ככל שהמספר גבוה יותר רואים יותר מהרקע.",
            ]),
            ("בהיר וכהה",
            [
                "בהגדרות המהירות (Win+A) יש לחצן \"מצב כהה\" שמחליף בבת אחת גם את Windows וגם את NewDesk.",
                "מצב כהה אוטומטי: בהגדרות > \"צבעים\" בוחרים מהשקיעה עד הזריחה (לפי היישוב שנבחר למזג האוויר) או לפי שעות. החלפה ידנית באמצע נשארת עד המעבר הבא.",
            ]),
        ]),
        new("", "שורת המשימות", "השורה מחולקת לשלושה חלקים: ההתחלה, אזור היישומים והפינה. כל פריט יכול לעבור לכל חלק, בכל סדר, או להיות מוסתר.",
        [
            ("יישומים",
            [
                "לחיצה מחליפה לחלון או ממזערת אותו, לחיצה בגלגלת פותחת עוד עותק.",
                "ריחוף מעל יישום מראה תצוגה חיה של חלונותיו. X או לחיצה בגלגלת סוגרים חלון.",
                "לחיצה ימנית מראה את רשימת הקפיצה של התוכנה: פריטים אחרונים, מוצמדים ומשימות.",
                "\"תמיד למעלה\" בלחיצה ימנית על חלון פתוח משאיר אותו מעל כל החלונות. לחיצה נוספת מבטלת.",
                "כשתוכנה מעתיקה או מורידה, הקו שמתחת לסמל שלה מראה כמה כבר נעשה: כתום כשהיא בהשהיה, אדום כשיש תקלה.",
                "גררו לחצן הצידה כדי לשנות סדר. הצמדות נשמרות לכל דף שולחן עבודה בנפרד.",
            ]),
            ("התאמה",
            [
                "גובה השורה, יישור במרכז או בצד, ושלוש דרגות צפיפות: רגיל, בינוני וצפוף.",
                "תאריך לועזי, עברי או שניהם, אחוזי סוללה, שפת המקלדת.",
                "כיתוב משלכם: שורת טקסט קבועה על השורה.",
                "תקציר התראות: התראות חדשות רצות על השורה עד שפותחים את לוח ההתראות.",
                "לחצנים לבחירה: חיפוש קבצים, סגירת כל החלונות (בהגדרות בוחרים אם לשאול לפני) ופס דק להצגת שולחן העבודה.",
                "Win+1 עד Win+9 פותחים את היישום שבמקום הזה בשורה.",
            ]),
            ("קבוצות הפעלה",
            [
                "קבוצה פותחת בלחיצה אחת כמה תוכנות, תיקיות, קבצים ואתרים. יוצרים אותה בהגדרות > \"קבוצות הפעלה\".",
                "אפשר לנעוץ קבוצה לשורת המשימות, והיא נמצאת גם בלחיצה ימנית על הרקע של שולחן העבודה.",
            ]),
            ("מצב עריכה",
            [
                "לחיצה ימנית על מקום ריק בשורה > \"עריכה\". המסך מחשיך, וכל חלק של השורה מקבל מסגרת.",
                "גוררים חלק למקום אחר, גם לחלק אחר של השורה. האיקס האדום בפינה מסתיר אותו.",
                "בחלונית שמעל השורה מחזירים חלקים מוסתרים, ובוחרים יישור וגובה. לחיצה על המסך הכהה מסיימת.",
            ]),
        ]),
        new("", "תפריט התחל", "מקש Windows או לחצן התחל פותחים את תפריט התחל של NewDesk.",
        [
            ("ב־Windows 11",
            [
                "יישומים מוצמדים למעלה. גררו יישום על יישום אחר כדי ליצור תיקייה, או לצד כדי לשנות סדר.",
                "קבצים אחרונים, ומתחתם כל היישומים לפי אותיות.",
                "אפשר להציג את כל היישומים כרשת סמלים עם גרירה: בהגדרות, תחת \"התחל\".",
                "בהגדרות, תחת \"התחל\", בוחרים מספר עמודות, גודל סמלים והאם להציג שמות. זה חל על המוצמדים ועל רשת כל היישומים.",
            ]),
            ("באנדרואיד ובמק",
            [
                "מגש יישומים בכל המסך. גררו יישום על יישום כדי ליצור תיקייה, וגררו כדי לסדר.",
                "בהגדרות בוחרים מספר עמודות, גודל סמלים והאם להציג שמות.",
            ]),
            ("חיפוש",
            [
                "פשוט מתחילים להקליד. אפשר ראשי תיבות (vsc), ומילים שהוקלדו בשפה הלא נכונה מתוקנות (\"akuo\" מוצע כ\"שלום\").",
                "Enter פותח את התוצאה הראשונה, החצים זזים ביניהן, Esc מנקה וסוגר.",
            ]),
        ]),
        new("", "שולחן העבודה ודפים", "כמו מסכי הבית בטלפון: כמה דפי שולחן עבודה, לכל אחד תיקייה ותמונת רקע משלו.",
        [
            ("דפים",
            [
                "מעבר בין דפים: החצים והנקודות בתחתית המסך, החלקה בשתי אצבעות, גלגלת מעל הנקודות, או Page Up / Page Down.",
                "דף חדש: לחצן ה־+ או לחיצה ימנית על הרקע > \"הוסף שולחן עבודה\".",
                "רקע מתחלף: לחיצה ימנית על הרקע > \"רקע מתחלף מתיקיית תמונות\". אחר כך אפשר לבחור כל כמה זמן, סדר אקראי או \"התמונה הבאה\". לכל דף תיקייה משלו.",
                "גררו סמלים לקצה המסך או על נקודה של דף כדי להעביר אותם לדף אחר.",
            ]),
            ("סמלים ותפריט",
            [
                "לחיצה ימנית על פריט מראה את התפריט של NewDesk יחד עם פריטים מתוכנות אחרות (למשל 7-Zip או סריקת אנטי־וירוס).",
                "\"הצג אפשרויות נוספות\" (או Shift + לחיצה ימנית) פותח את התפריט המלא של Windows.",
                "לחיצה ימנית על הרקע > \"מיין לפי\": שם, סוג, תאריך או גודל. בחירה חוזרת באותו מיון הופכת את הסדר, ו\"חזור לסידור הקודם\" מבטל.",
                "F2 משנה שם, Delete מוחק לסל המיחזור, Ctrl+C / Ctrl+X / Ctrl+V מעתיקים ומדביקים.",
                "בחירה של כמה סמלים: גרירת מלבן על שטח ריק, או Ctrl + לחיצה.",
                "בהגדרות: יישור לרשת, תיבות סימון, ומיקום חופשי.",
            ]),
        ]),
        new("", "תיקיות בשולחן העבודה", "תיקיות שקיימות רק על המסך, כמו באנדרואיד. הקבצים לא זזים בדיסק.",
        [
            ("יצירה",
            [
                "גררו סמל על מרכזו של סמל אחר, או על תיקייה קיימת.",
                "או סמנו שני סמלים ומעלה, לחיצה ימנית > \"קבץ לתיקייה\".",
            ]),
            ("שימוש",
            [
                "לחיצה פותחת את התיקייה: שם אפשר לשנות לה שם, לפתוח פריט או לגרור פריט החוצה.",
                "תיקייה שנשאר בה פריט אחד מתבטלת מעצמה.",
                "מראה התיקייה מתחלף לפי הסגנון: ריבוע מעוגל ב־Windows, עיגול באנדרואיד, תשעה סמלים במק.",
            ]),
        ]),
        new("", "ווידג'טים", "לוח ווידג'טים משלכם, ווידג'טים על שולחן העבודה, בשני גדלים.",
        [
            ("הווידג'טים",
            [
                "שעון, היום, מזג אוויר, חדשות, מצב המחשב, התראות, פתקים, תזכורות, טיימר, זמני היום, מה מתנגן עכשיו, סוללה ותמונות.",
                "בלוח, \"עריכה\": עין על כל חלק מסתירה אותו, חצים וידית גרירה משנים את הסדר, ואפשר להחליף צדדים בזוג. חלק מוסתר לא משאיר מקום ריק.",
                "בלוח: לחיצה ימנית > \"הוסף לשולחן העבודה\", או גררו את הווידג'ט אל השולחן.",
                "על השולחן: לחיצה ימנית על הרקע > \"הוסף ווידג'ט\".",
            ]),
            ("על שולחן העבודה",
            [
                "גררו ווידג'ט כדי להזיז אותו. כשיישור לרשת פעיל, הוא מתיישר לרשת הסמלים.",
                "לחיצה ימנית: קטן, גדול או הסר.",
                "כל ווידג'ט שייך לדף שבו הנחתם אותו.",
            ]),
        ]),
        new("\uE721", "חיפוש קבצים", "חיפוש מיידי לפי שם בכל הכוננים, כמו Everything.",
        [
            ("פתיחה",
            [
                "Ctrl+Alt+F (אפשר לבחור צירוף אחר בהגדרות > \"חיפוש קבצים\"), הלחצן בשורת המשימות, או \"חפש קבצים\" בתפריט התחל.",
                "בפעם הראשונה NewDesk קורא את הכוננים ברקע, תוך דקה בערך. אחר כך הרשימה נשמרת ומתעדכנת לבד.",
            ]),
            ("חיפוש",
            [
                "תיבה ריקה מציגה הכל, וכל מילה מצמצמת. גוללים לסוף הרשימה והיא ממשיכה להיטען.",
                "בחירת סוג ליד התיבה: תיקיות, מסמכים, תמונות, שמע, וידאו, ארכיונים או תוכנות.",
                "חיפוש בתוך תיקייה: שם התיקייה, נקודתיים ומה שמחפשים, למשל ספרים:משנה ברורה.",
                "גם: *.pdf, ext:docx, folder: או file:, וחלק מנתיב עם \\.",
                "לחיצה על כותרת עמודה ממיינת לפי שם, נתיב, גודל או תאריך.",
            ]),
            ("פעולות",
            [
                "Enter או לחיצה כפולה פותחים, Ctrl+Enter פותח את התיקייה, לחיצה ימנית מראה תפריט מלא. אפשר לגרור קבצים החוצה.",
                "בהגדרות (גלגל השיניים ליד התיבה): תיקיות קודם, הסתרת קבצים מוסתרים וקובצי מערכת, תיקיות שלא נכללות, וחיפוש רק בתיקיות מסוימות.",
            ]),
        ]),
        new("", "תזכורות וטיימר", "תזכורות מקופצות עם צליל, וטיימר שמצלצל בסופו.",
        [
            ("תזכורת",
            [
                "כתבו את הטקסט ואת השעה: \"21:30\" לשעה מסוימת, או \"+10\" לעוד עשר דקות.",
                "בזמן שנקבע מופיע חלון עם צליל, ולחצן \"עוד 5 דקות\".",
            ]),
            ("צלילים",
            [
                "בהגדרות, תחת \"לוח הווידג'טים\", בוחרים צליל לתזכורות וצליל לטיימר מתוך צלילי Windows, או ללא צליל.",
                "לחצן \"השמע\" משמיע את הצליל לבדיקה. הצליל נעצר כשסוגרים את החלון.",
            ]),
        ]),
        new("", "חדשות, מזג אוויר וזמני היום", "מידע מתעדכן על השורה ובווידג'טים.",
        [
            ("מזג אוויר",
            [
                "בחרו עיר מהרשימה (ירושלים, בני ברק, מודיעין עילית, ביתר עילית ועוד), או הקלידו כל עיר אחרת.",
                "הנתונים מ־Open-Meteo, חינם ובלי חשבון. נשלח רק שם העיר.",
            ]),
            ("חדשות",
            [
                "בחרו אתר מהרשימה, והוסיפו כמה אתרים נוספים בתיבה \"אתרים נוספים\", כתובת בכל שורה.",
                "הכותרות מכל האתרים מתמזגות, החדשות ביותר קודם, עם תמונת הכתבה ושם האתר.",
            ]),
            ("זמני היום",
            [
                "עלות השחר, הנץ, סוף זמן קריאת שמע ותפילה, חצות, מנחה, פלג המנחה, שקיעה וצאת הכוכבים, לפי העיר שנבחרה.",
                "בגודל קטן מוצגים הזמנים הקרובים, בגדול כל היום. הזמן הבא מודגש.",
                "הזמנים מחושבים לפי שיטות מקובלות. לשאלות הלכה יש לברר עם רב.",
            ]),
        ]),
        new("", "מקשי קיצור ומחוות", "רוב הקיצורים של Windows ממשיכים לעבוד כרגיל.",
        [
            ("מקלדת",
            [
                "Windows: תפריט התחל. Alt+Tab: מעבר בין חלונות עם תצוגה חיה, בעיצוב של הסגנון שבחרתם.",
                "Win+D: שולחן העבודה. Win+E: סייר הקבצים (או Files). Win+A: הגדרות מהירות. Win+N: התראות. Win+W: ווידג'טים.",
                "Win + חצים: הצמדת חלון לחצי, לרבע או למסך מלא.",
                "Win+V: לוח העתקה עם היסטוריה שנשמרת גם אחרי הפעלה מחדש, הצמדה, תמונות וצילומי מסך.",
                "Win+Shift+S או PrintScreen: כלי החיתוך של NewDesk. בוחרים אזור והוא מועתק; אפשר לשמור אותו או לחלץ ממנו טקסט, גם בעברית. Win+Shift+T פותח ישר במצב טקסט.",
                "אחרי שלוקחים אזור במסך, \"סימון\" מאפשר להוסיף חץ, מסגרת, מרקר וכיתוב, ולטשטש פרטים אישיים. אחרי טשטוש, התמונה המקורית נמחקת מההיסטוריה של NewDesk. אם היסטוריית הלוח של Windows פעילה, היא נשארת שם.",
                "Ctrl+Alt+F: חיפוש קבצים. Win+1 עד Win+9: היישומים שבשורה.",
                "כש-NewDesk הוא המעטפת: Win+Ctrl+D מרחב עבודה חדש (כמו שולחנות העבודה הווירטואליים של Windows), Win+Ctrl+חצים מעבר ביניהם, Win+Ctrl+F4 סגירה, Win+Ctrl+Shift+חצים מעבר עם החלון שבחזית, Win+Tab מציג את כולם.",
                "Ctrl+Alt+Shift+F12: יציאת חירום, Windows חוזר כמו שהיה.",
            ]),
            ("התראות",
            [
                "חלונות ההתראה של NewDesk מחליפים את אלה של Windows (ההתראות עדיין נשמרות ברשימה). בהגדרות בוחרים כמה זמן כל אחד מוצג, משנייה ועד 2 דקות.",
                "\"נא לא להפריע\" בהגדרות המהירות (Win+A): בלי התראות קופצות לשעה, עד הבוקר או עד שמכבים. במסך מלא הן לא קופצות גם בלי זה. הכול נשמר ברשימה, ותזכורות שלכם מופיעות תמיד.",
            ]),
            ("קול",
            [
                "בהגדרות המהירות (Win+A), החץ ליד עוצמת הקול פותח את עמוד הקול: שם בוחרים רמקולים או אוזניות, ועוצמה לכל תוכנה.",
            ]),
            ("משטח מגע",
            [
                "שלוש אצבעות למעלה: כל החלונות. למטה: שולחן העבודה. לצדדים: החלון הקודם. הקשה: תפריט התחל.",
                "ארבע אצבעות לצדדים: מעבר בין דפי שולחן העבודה. הקשה: התראות.",
                "שתי אצבעות לצדדים על שולחן העבודה: מעבר דף.",
            ]),
        ]),
        new("", "NewDesk במקום Explorer", "אפשר להפעיל את NewDesk כמעטפת היחידה של Windows, בלי Explorer ברקע.",
        [
            ("הפעלה",
            [
                "בהגדרות > \"מעטפת Windows\" > \"הפוך את NewDesk למעטפת\". השינוי חל מהכניסה הבאה למחשב, ורק למשתמש שלכם.",
                "\"חזור לאקספלורר\" מחזיר את המצב הקודם מיד.",
            ]),
            ("מה NewDesk עושה במקום Explorer",
            [
                "מפעיל את התוכנות ואת האפליקציות מהחנות שמוגדרות לעלות עם המחשב (בהגדרות > \"הפעלה עם המחשב\" אפשר לבחור).",
                "מרחבי עבודה (שולחנות עבודה וירטואליים), חלונית עוצמת קול ובהירות, Win+PrintScreen לצילום מסך, Alt+Tab והצמדת חלונות.",
                "כשיוצאים מ-NewDesk או שהוא נעצר, כל החלונות ממרחבי עבודה אחרים חוזרים להיות גלויים.",
            ]),
            ("רשת ביטחון",
            [
                "החזקת Shift בזמן הכניסה: Explorer לכניסה הזאת.",
                "אם NewDesk קורס שלוש פעמים בתוך שתי דקות, Explorer חוזר להיות המעטפת לתמיד.",
                "אם הכל נכשל: Ctrl+Shift+Esc > הפעל משימה חדשה > restore-explorer.cmd מתיקיית NewDesk.",
            ]),
        ]),
    ];
}
