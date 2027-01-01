-- מסד נתונים לבדיקות: ReportDemoPayroll. 20 טבלאות, 5,000 שורות בכל אחת.
-- המפתח בכל הטבלאות: hevra, year1, month1, oved. הטבלה הראשית היא main_kh, וכל השאר מקושרות אליה.
-- בנוסף: hevrot עם שמות החברות, ש-main_kh מצביעה עליה, טבלאות שמות לקודים (סניפים, מחלקות, חודשים, דרגות, מעריכים, מנות), ו-Table_dt ו-Table_columns עם השמות בעברית.
-- בכל טבלה 5 חברות. בכל חברה 50 עובדים, וכל עובד מופיע ב-20 חודשים: 05/2025 עד 12/2026.
-- כל הנתונים הומצאו. השיעורים של המס ושל הביטוח אינם השיעורים שבחוק.
-- מריצים ב-SQL Server Management Studio, בשרת בדיקות. אם כבר קיים מסד בשם הזה, הסקריפט נעצר ולא משנה דבר.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_ID(N'ReportDemoPayroll') IS NOT NULL
BEGIN
    RAISERROR(N'המסד ReportDemoPayroll כבר קיים. כדי ליצור אותו מחדש, מחקו אותו קודם.', 16, 1);
    SET NOEXEC ON;
END
GO
CREATE DATABASE ReportDemoPayroll;
GO
USE ReportDemoPayroll;
GO

CREATE TABLE dbo.main_kh (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    shem_prati nvarchar(30) NOT NULL,
    shem_mishpaha nvarchar(30) NOT NULL,
    sniff int NOT NULL,
    mahlaka int NOT NULL,
    ahuz_misra int NOT NULL,
    taarich_tashlum date NOT NULL,
    bruto decimal(10, 2) NOT NULL,
    nikuyim decimal(10, 2) NOT NULL,
    neto decimal(10, 2) NOT NULL,
    CONSTRAINT PK_main_kh PRIMARY KEY (hevra, year1, month1, oved)
);
CREATE TABLE dbo.pratim (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    taarich_leida date NOT NULL,
    taarich_avoda date NOT NULL,
    ir nvarchar(30) NOT NULL,
    matzav_mishpahti nvarchar(20) NOT NULL,
    yeladim int NOT NULL,
    CONSTRAINT PK_pratim PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_pratim_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.tashlumim (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    sachar_yesod decimal(10, 2) NOT NULL,
    nosafot decimal(10, 2) NOT NULL,
    bonus decimal(10, 2) NOT NULL,
    nesiot decimal(10, 2) NOT NULL,
    havraa decimal(10, 2) NOT NULL,
    sach_tashlumim decimal(10, 2) NOT NULL,
    CONSTRAINT PK_tashlumim PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_tashlumim_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.nikuyim (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    mas decimal(10, 2) NOT NULL,
    leumi decimal(10, 2) NOT NULL,
    briut decimal(10, 2) NOT NULL,
    pensia decimal(10, 2) NOT NULL,
    hishtalmut decimal(10, 2) NOT NULL,
    halvaa decimal(10, 2) NOT NULL,
    sach_nikuyim decimal(10, 2) NOT NULL,
    CONSTRAINT PK_nikuyim PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_nikuyim_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.mas_hachnasa (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    nekudot_zikui decimal(4, 2) NOT NULL,
    sachar_hayav decimal(10, 2) NOT NULL,
    ahuz_mas decimal(5, 2) NOT NULL,
    mas decimal(10, 2) NOT NULL,
    CONSTRAINT PK_mas_hachnasa PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_mas_hachnasa_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.bituah_leumi (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    sachar_mevutah decimal(10, 2) NOT NULL,
    helek_oved decimal(10, 2) NOT NULL,
    helek_maavid decimal(10, 2) NOT NULL,
    CONSTRAINT PK_bituah_leumi PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_bituah_leumi_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.bituah_briut (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    kupat_holim nvarchar(20) NOT NULL,
    sachar_mevutah decimal(10, 2) NOT NULL,
    sachum decimal(10, 2) NOT NULL,
    CONSTRAINT PK_bituah_briut PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_bituah_briut_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.pensia (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    shem_kupa nvarchar(30) NOT NULL,
    sachar_kovea decimal(10, 2) NOT NULL,
    helek_oved decimal(10, 2) NOT NULL,
    helek_maavid decimal(10, 2) NOT NULL,
    pitzuim decimal(10, 2) NOT NULL,
    CONSTRAINT PK_pensia PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_pensia_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.keren_hishtalmut (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    zakai bit NOT NULL,
    helek_oved decimal(10, 2) NOT NULL,
    helek_maavid decimal(10, 2) NOT NULL,
    CONSTRAINT PK_keren_hishtalmut PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_keren_hishtalmut_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.nochahut (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    yemei_avoda int NOT NULL,
    yemei_hufsha int NOT NULL,
    yemei_mahala int NOT NULL,
    yemei_nochahut int NOT NULL,
    shaot decimal(6, 2) NOT NULL,
    CONSTRAINT PK_nochahut PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_nochahut_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.shaot_nosafot (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    shaot_125 decimal(6, 2) NOT NULL,
    shaot_150 decimal(6, 2) NOT NULL,
    taarif decimal(10, 2) NOT NULL,
    sachum decimal(10, 2) NOT NULL,
    CONSTRAINT PK_shaot_nosafot PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_shaot_nosafot_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.hufsha (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    yitra_kodemet decimal(7, 2) NOT NULL,
    zikui decimal(5, 2) NOT NULL,
    nitzul decimal(5, 2) NOT NULL,
    yitra decimal(7, 2) NOT NULL,
    CONSTRAINT PK_hufsha PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_hufsha_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.mahala (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    yitra_kodemet decimal(7, 2) NOT NULL,
    zikui decimal(5, 2) NOT NULL,
    nitzul decimal(5, 2) NOT NULL,
    yitra decimal(7, 2) NOT NULL,
    CONSTRAINT PK_mahala PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_mahala_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.havraa (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    yemei_zakaut int NOT NULL,
    taarif decimal(10, 2) NOT NULL,
    sachum decimal(10, 2) NOT NULL,
    CONSTRAINT PK_havraa PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_havraa_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.nesiot (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    merhak_km int NOT NULL,
    emtzai nvarchar(20) NOT NULL,
    yamim int NOT NULL,
    sachum decimal(10, 2) NOT NULL,
    CONSTRAINT PK_nesiot PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_nesiot_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.halvaot (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    sachum_halvaa decimal(10, 2) NOT NULL,
    tashlum_mispar int NOT NULL,
    hehzer decimal(10, 2) NOT NULL,
    yitra decimal(10, 2) NOT NULL,
    CONSTRAINT PK_halvaot PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_halvaot_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.ofen_tashlum (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    ofen nvarchar(20) NOT NULL,
    mispar_mana int NOT NULL,
    shulam bit NOT NULL,
    sachum decimal(10, 2) NOT NULL,
    CONSTRAINT PK_ofen_tashlum PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_ofen_tashlum_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.alut_maavid (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    bruto decimal(10, 2) NOT NULL,
    leumi decimal(10, 2) NOT NULL,
    pensia decimal(10, 2) NOT NULL,
    hishtalmut decimal(10, 2) NOT NULL,
    sach_alut decimal(10, 2) NOT NULL,
    CONSTRAINT PK_alut_maavid PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_alut_maavid_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.haarachot (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    tziyun int NOT NULL,
    maarich int NOT NULL,
    heara nvarchar(50) NULL,
    CONSTRAINT PK_haarachot PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_haarachot_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
CREATE TABLE dbo.heskemim (
    hevra int NOT NULL,
    year1 int NOT NULL,
    month1 int NOT NULL,
    oved int NOT NULL,
    tafkid nvarchar(30) NOT NULL,
    sug_heskem nvarchar(20) NOT NULL,
    darga int NOT NULL,
    vetek int NOT NULL,
    CONSTRAINT PK_heskemim PRIMARY KEY (hevra, year1, month1, oved),
    CONSTRAINT FK_heskemim_main_kh FOREIGN KEY (hevra, year1, month1, oved) REFERENCES dbo.main_kh (hevra, year1, month1, oved)
);
GO
-- הנתונים אקראיים, אבל זהים בכל הרצה. הסכומים מתאימים זה לזה בין הטבלאות.
WITH n AS (SELECT TOP (50) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects),
k AS (
    SELECT c.i AS hevra, e.i AS nr, m.i AS n, DATEADD(MONTH, m.i - 1, CONVERT(date, '20250501')) AS hodesh
    FROM n AS c CROSS JOIN n AS e CROSS JOIN n AS m WHERE c.i <= 5 AND m.i <= 20
),
r AS (
    SELECT k.*,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 1, 4)))) AS e1,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 5, 4)))) AS e2,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 9, 4)))) AS e3,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 13, 4)))) AS e4,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 17, 4)))) AS e5,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 21, 4)))) AS e6,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 25, 4)))) AS e7,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.a, 29, 4)))) AS e8,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 1, 4)))) AS e9,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 5, 4)))) AS e10,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 9, 4)))) AS e11,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 13, 4)))) AS e12,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 17, 4)))) AS e13,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 21, 4)))) AS e14,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 25, 4)))) AS e15,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.b, 29, 4)))) AS e16,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 1, 4)))) AS m1,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 5, 4)))) AS m2,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 9, 4)))) AS m3,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 13, 4)))) AS m4,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 17, 4)))) AS m5,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 21, 4)))) AS m6,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 25, 4)))) AS m7,
        ABS(CONVERT(bigint, CONVERT(int, SUBSTRING(x.c, 29, 4)))) AS m8
    FROM k CROSS APPLY (SELECT HASHBYTES('SHA2_256', CONCAT('a', k.hevra, '-', k.nr)) AS a, HASHBYTES('SHA2_256', CONCAT('b', k.hevra, '-', k.nr)) AS b, HASHBYTES('SHA2_256', CONCAT('c', k.hevra, '-', k.nr, '-', k.n)) AS c) AS x
),
p AS (
    SELECT r.*, CONVERT(int, r.hevra * 1000 + r.nr) AS oved, CHOOSE(1 + r.e12 % 25, N'דנה', N'יוסי', N'נועה', N'איתי', N'מיכל', N'אורי', N'תמר', N'רון', N'שירה', N'עומר', N'יעל', N'גיא', N'הילה', N'אלון', N'ליאת', N'עידו', N'מאיה', N'ניר', N'רותם', N'אסף', N'ענת', N'בועז', N'גלית', N'סמיר', N'לינה') AS shem_prati, CHOOSE(1 + r.e13 % 23, N'כהן', N'לוי', N'מזרחי', N'פרץ', N'ביטון', N'דהן', N'אברהם', N'פרידמן', N'מלכה', N'אזולאי', N'כץ', N'יוסף', N'עמר', N'אוחיון', N'חדד', N'גבאי', N'שפירא', N'סגל', N'חורי', N'מנסור', N'רוזן', N'גולן', N'ברק') AS shem_mishpaha,
        CONVERT(int, 1 + r.e14 % 4) AS sniff, CONVERT(int, 10 * (1 + r.e15 % 8)) AS mahlaka, CHOOSE(1 + r.e16 % 5, 50, 75, 100, 100, 100) AS misra,
        DATEADD(DAY, -(r.e10 % 5000), CONVERT(date, '20250501')) AS taarich_avoda, DATEADD(MONTH, 1, r.hodesh) AS next_month,
        CONVERT(int, 20 + r.n % 3) AS yamim, CONVERT(int, CASE WHEN r.m1 % 3 = 0 THEN 1 + r.m2 % 3 ELSE 0 END) AS hufsha, CONVERT(int, CASE WHEN r.m3 % 6 = 0 THEN 1 + r.m4 % 3 ELSE 0 END) AS mahala,
        CONVERT(decimal(10, 2), 70 + r.e9 % 1200 / 10.0) AS taarif, CONVERT(decimal(6, 2), r.m5 % 49 / 2.0) AS shaot_n, CONVERT(int, 2 + r.e6 % 45) AS merhak, CHOOSE(1 + r.e7 % 4, N'רכב', N'אוטובוס', N'רכבת', N'אופניים') AS emtzai,
        CONVERT(decimal(10, 2), CASE WHEN r.e5 % 4 = 0 THEN 2400 * (1 + r.e8 % 10) ELSE 0 END) AS keren, CONVERT(int, 5 + r.e11 % 6) AS havraa_yamim, CASE WHEN r.e3 % 3 = 0 THEN 0 ELSE 1 END AS zakai, CONVERT(decimal(5, 2), 5 + r.e2 % 15) AS mas_p
    FROM r
),
q AS (
    SELECT p.*, p.yamim - p.hufsha - p.mahala AS nochahut, CONVERT(decimal(6, 2), FLOOR(p.shaot_n / 4)) AS shaot_150,
        CONVERT(decimal(10, 2), ROUND(p.taarif * 182 * p.misra / 100, 0)) AS yesod, CONVERT(decimal(10, 2), CASE WHEN p.m6 % 8 = 0 THEN 500 * (1 + p.m7 % 8) ELSE 0 END) AS bonus,
        CONVERT(decimal(10, 2), CASE WHEN MONTH(p.hodesh) = 7 THEN 400 * p.havraa_yamim ELSE 0 END) AS havraa, CONVERT(decimal(10, 2), p.keren / 24) AS halvaa
    FROM p
),
g AS (
    SELECT q.*, CONVERT(decimal(10, 2), ROUND(q.taarif * ((q.shaot_n - q.shaot_150) * 1.25 + q.shaot_150 * 1.5), 2)) AS nosafot, CONVERT(decimal(10, 2), CASE WHEN q.emtzai = N'אופניים' THEN 0 ELSE q.nochahut * (10 + q.merhak / 2) END) AS nesiot
    FROM q
),
b AS (SELECT g.*, CONVERT(decimal(10, 2), g.yesod + g.nosafot + g.bonus + g.nesiot + g.havraa) AS bruto FROM g),
f AS (
    SELECT b.*, CONVERT(decimal(10, 2), ROUND(b.bruto * b.mas_p / 100, 2)) AS mas, CONVERT(decimal(10, 2), ROUND(b.bruto * 0.04, 2)) AS leumi, CONVERT(decimal(10, 2), ROUND(b.bruto * 0.06, 2)) AS leumi_m,
        CONVERT(decimal(10, 2), ROUND(b.bruto * 0.04, 2)) AS briut, CONVERT(decimal(10, 2), ROUND(b.yesod * 0.06, 2)) AS pensia, CONVERT(decimal(10, 2), ROUND(b.yesod * 0.065, 2)) AS pensia_m,
        CONVERT(decimal(10, 2), ROUND(b.yesod * 0.08, 2)) AS pitzuim, CONVERT(decimal(10, 2), ROUND(b.yesod * 0.025 * b.zakai, 2)) AS hisht
    FROM b
)
SELECT f.*, YEAR(f.hodesh) AS year1, MONTH(f.hodesh) AS month1, CONVERT(decimal(10, 2), f.mas + f.leumi + f.briut + f.pensia + f.hisht + f.halvaa) AS nikuyim,
    SUM(1.5 - f.hufsha) OVER (PARTITION BY f.oved ORDER BY f.n ROWS UNBOUNDED PRECEDING) - (1.5 - f.hufsha) AS h_kodem,
    SUM(1.5 - f.mahala) OVER (PARTITION BY f.oved ORDER BY f.n ROWS UNBOUNDED PRECEDING) - (1.5 - f.mahala) AS m_kodem
INTO #s FROM f;

BEGIN TRANSACTION;
INSERT INTO dbo.main_kh (hevra, year1, month1, oved, shem_prati, shem_mishpaha, sniff, mahlaka, ahuz_misra, taarich_tashlum, bruto, nikuyim, neto)
SELECT s.hevra, s.year1, s.month1, s.oved, s.shem_prati, s.shem_mishpaha, s.sniff, s.mahlaka, s.misra, DATEFROMPARTS(YEAR(s.next_month), MONTH(s.next_month), 9), s.bruto, s.nikuyim, s.bruto - s.nikuyim
FROM #s AS s;
INSERT INTO dbo.pratim (hevra, year1, month1, oved, taarich_leida, taarich_avoda, ir, matzav_mishpahti, yeladim)
SELECT s.hevra, s.year1, s.month1, s.oved, DATEADD(DAY, s.e1 % 14000, '19650101'), s.taarich_avoda, CHOOSE(1 + s.e2 % 12, N'תל אביב', N'ירושלים', N'חיפה', N'באר שבע', N'רחובות', N'נתניה', N'אשדוד', N'מודיעין', N'רמלה', N'עפולה', N'אילת', N'נצרת'), CHOOSE(1 + s.e3 % 4, N'רווק', N'נשוי', N'גרוש', N'אלמן'), s.e4 % 5
FROM #s AS s;
INSERT INTO dbo.tashlumim (hevra, year1, month1, oved, sachar_yesod, nosafot, bonus, nesiot, havraa, sach_tashlumim)
SELECT s.hevra, s.year1, s.month1, s.oved, s.yesod, s.nosafot, s.bonus, s.nesiot, s.havraa, s.bruto
FROM #s AS s;
INSERT INTO dbo.nikuyim (hevra, year1, month1, oved, mas, leumi, briut, pensia, hishtalmut, halvaa, sach_nikuyim)
SELECT s.hevra, s.year1, s.month1, s.oved, s.mas, s.leumi, s.briut, s.pensia, s.hisht, s.halvaa, s.nikuyim
FROM #s AS s;
INSERT INTO dbo.mas_hachnasa (hevra, year1, month1, oved, nekudot_zikui, sachar_hayav, ahuz_mas, mas)
SELECT s.hevra, s.year1, s.month1, s.oved, 2.25 + (s.e5 % 9) * 0.25, s.bruto, s.mas_p, s.mas
FROM #s AS s;
INSERT INTO dbo.bituah_leumi (hevra, year1, month1, oved, sachar_mevutah, helek_oved, helek_maavid)
SELECT s.hevra, s.year1, s.month1, s.oved, s.bruto, s.leumi, s.leumi_m
FROM #s AS s;
INSERT INTO dbo.bituah_briut (hevra, year1, month1, oved, kupat_holim, sachar_mevutah, sachum)
SELECT s.hevra, s.year1, s.month1, s.oved, CHOOSE(1 + s.e6 % 4, N'קופה א', N'קופה ב', N'קופה ג', N'קופה ד'), s.bruto, s.briut
FROM #s AS s;
INSERT INTO dbo.pensia (hevra, year1, month1, oved, shem_kupa, sachar_kovea, helek_oved, helek_maavid, pitzuim)
SELECT s.hevra, s.year1, s.month1, s.oved, CHOOSE(1 + s.e7 % 5, N'קרן אלון', N'קרן ברוש', N'קרן גפן', N'קרן דקל', N'קרן הדר'), s.yesod, s.pensia, s.pensia_m, s.pitzuim
FROM #s AS s;
INSERT INTO dbo.keren_hishtalmut (hevra, year1, month1, oved, zakai, helek_oved, helek_maavid)
SELECT s.hevra, s.year1, s.month1, s.oved, s.zakai, s.hisht, s.hisht * 3
FROM #s AS s;
INSERT INTO dbo.nochahut (hevra, year1, month1, oved, yemei_avoda, yemei_hufsha, yemei_mahala, yemei_nochahut, shaot)
SELECT s.hevra, s.year1, s.month1, s.oved, s.yamim, s.hufsha, s.mahala, s.nochahut, s.nochahut * 8.5 + s.shaot_n
FROM #s AS s;
INSERT INTO dbo.shaot_nosafot (hevra, year1, month1, oved, shaot_125, shaot_150, taarif, sachum)
SELECT s.hevra, s.year1, s.month1, s.oved, s.shaot_n - s.shaot_150, s.shaot_150, s.taarif, s.nosafot
FROM #s AS s;
INSERT INTO dbo.hufsha (hevra, year1, month1, oved, yitra_kodemet, zikui, nitzul, yitra)
SELECT s.hevra, s.year1, s.month1, s.oved, 10 + s.h_kodem, 1.5, s.hufsha, 10 + s.h_kodem + 1.5 - s.hufsha
FROM #s AS s;
INSERT INTO dbo.mahala (hevra, year1, month1, oved, yitra_kodemet, zikui, nitzul, yitra)
SELECT s.hevra, s.year1, s.month1, s.oved, 30 + s.m_kodem, 1.5, s.mahala, 30 + s.m_kodem + 1.5 - s.mahala
FROM #s AS s;
INSERT INTO dbo.havraa (hevra, year1, month1, oved, yemei_zakaut, taarif, sachum)
SELECT s.hevra, s.year1, s.month1, s.oved, s.havraa_yamim, 400, s.havraa
FROM #s AS s;
INSERT INTO dbo.nesiot (hevra, year1, month1, oved, merhak_km, emtzai, yamim, sachum)
SELECT s.hevra, s.year1, s.month1, s.oved, s.merhak, s.emtzai, s.nochahut, s.nesiot
FROM #s AS s;
INSERT INTO dbo.halvaot (hevra, year1, month1, oved, sachum_halvaa, tashlum_mispar, hehzer, yitra)
SELECT s.hevra, s.year1, s.month1, s.oved, s.keren, CASE WHEN s.keren > 0 THEN s.n ELSE 0 END, s.halvaa, s.keren - s.halvaa * s.n
FROM #s AS s;
INSERT INTO dbo.ofen_tashlum (hevra, year1, month1, oved, ofen, mispar_mana, shulam, sachum)
SELECT s.hevra, s.year1, s.month1, s.oved, CHOOSE(1 + CASE WHEN s.e8 % 10 = 0 THEN 1 ELSE 0 END % 2, N'העברה בנקאית', N'המחאה'), s.hevra * 1000 + s.n, CASE WHEN s.n = 20 THEN 0 ELSE 1 END, s.bruto - s.nikuyim
FROM #s AS s;
INSERT INTO dbo.alut_maavid (hevra, year1, month1, oved, bruto, leumi, pensia, hishtalmut, sach_alut)
SELECT s.hevra, s.year1, s.month1, s.oved, s.bruto, s.leumi_m, s.pensia_m + s.pitzuim, s.hisht * 3, s.bruto + s.leumi_m + s.pensia_m + s.pitzuim + s.hisht * 3
FROM #s AS s;
INSERT INTO dbo.haarachot (hevra, year1, month1, oved, tziyun, maarich, heara)
SELECT s.hevra, s.year1, s.month1, s.oved, 60 + s.m7 % 41, 1 + s.mahlaka, CASE s.m8 % 6 WHEN 0 THEN N'מצטיין החודש' WHEN 1 THEN N'נדרשת שיחה' END
FROM #s AS s;
INSERT INTO dbo.heskemim (hevra, year1, month1, oved, tafkid, sug_heskem, darga, vetek)
SELECT s.hevra, s.year1, s.month1, s.oved, CHOOSE(1 + s.e9 % 10, N'מתכנת', N'חשב שכר', N'נציג שירות', N'מנהל צוות', N'מחסנאי', N'אנליסט', N'מנהל חשבונות', N'איש מכירות', N'טכנאי', N'מזכיר'), CHOOSE(1 + s.e10 % 3, N'חודשי', N'שעתי', N'גלובלי'), 1 + s.e11 % 12, DATEDIFF(MONTH, s.taarich_avoda, s.hodesh) / 12
FROM #s AS s;
COMMIT;
DROP TABLE #s;
GO
-- החברות. main_kh מצביעה על הטבלה הזאת.
IF OBJECT_ID(N'dbo.hevrot') IS NULL
    CREATE TABLE dbo.hevrot (
        hevra int NOT NULL CONSTRAINT PK_hevrot PRIMARY KEY,
        shem_hevra nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.hevrot (hevra, shem_hevra)
SELECT v.hevra, v.shem_hevra
FROM (VALUES (1, N'אורן טכנולוגיות'), (2, N'גל שיווק'), (3, N'כרמל בנייה'), (4, N'דקל לוגיסטיקה'), (5, N'שחף מזון')) AS v (hevra, shem_hevra)
WHERE NOT EXISTS (SELECT 1 FROM dbo.hevrot AS h WHERE h.hevra = v.hevra);
IF OBJECT_ID(N'dbo.FK_main_kh_hevrot') IS NULL
    ALTER TABLE dbo.main_kh WITH CHECK ADD CONSTRAINT FK_main_kh_hevrot FOREIGN KEY (hevra) REFERENCES dbo.hevrot (hevra);
GO
-- טבלאות שמות לכל הקודים.
IF OBJECT_ID(N'dbo.sniffim') IS NULL
    CREATE TABLE dbo.sniffim (
        sniff int NOT NULL CONSTRAINT PK_sniffim PRIMARY KEY,
        shem_sniff nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.sniffim (sniff, shem_sniff)
SELECT v.sniff, v.shem_sniff
FROM (VALUES (1, N'תל אביב'), (2, N'ירושלים'), (3, N'חיפה'), (4, N'באר שבע')) AS v (sniff, shem_sniff)
WHERE NOT EXISTS (SELECT 1 FROM dbo.sniffim AS x WHERE x.sniff = v.sniff);
IF OBJECT_ID(N'dbo.FK_main_kh_sniffim') IS NULL
    ALTER TABLE dbo.main_kh WITH CHECK ADD CONSTRAINT FK_main_kh_sniffim FOREIGN KEY (sniff) REFERENCES dbo.sniffim (sniff);
GO
IF OBJECT_ID(N'dbo.mahlakot') IS NULL
    CREATE TABLE dbo.mahlakot (
        mahlaka int NOT NULL CONSTRAINT PK_mahlakot PRIMARY KEY,
        shem_mahlaka nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.mahlakot (mahlaka, shem_mahlaka)
SELECT v.mahlaka, v.shem_mahlaka
FROM (VALUES (10, N'הנהלה'), (20, N'כספים'), (30, N'משאבי אנוש'), (40, N'פיתוח'), (50, N'מכירות'), (60, N'שירות לקוחות'), (70, N'מחסן'), (80, N'תפעול')) AS v (mahlaka, shem_mahlaka)
WHERE NOT EXISTS (SELECT 1 FROM dbo.mahlakot AS x WHERE x.mahlaka = v.mahlaka);
IF OBJECT_ID(N'dbo.FK_main_kh_mahlakot') IS NULL
    ALTER TABLE dbo.main_kh WITH CHECK ADD CONSTRAINT FK_main_kh_mahlakot FOREIGN KEY (mahlaka) REFERENCES dbo.mahlakot (mahlaka);
GO
IF OBJECT_ID(N'dbo.hodashim') IS NULL
    CREATE TABLE dbo.hodashim (
        month1 int NOT NULL CONSTRAINT PK_hodashim PRIMARY KEY,
        shem_hodesh nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.hodashim (month1, shem_hodesh)
SELECT v.month1, v.shem_hodesh
FROM (VALUES (1, N'ינואר'), (2, N'פברואר'), (3, N'מרץ'), (4, N'אפריל'), (5, N'מאי'), (6, N'יוני'), (7, N'יולי'), (8, N'אוגוסט'), (9, N'ספטמבר'), (10, N'אוקטובר'), (11, N'נובמבר'), (12, N'דצמבר')) AS v (month1, shem_hodesh)
WHERE NOT EXISTS (SELECT 1 FROM dbo.hodashim AS x WHERE x.month1 = v.month1);
IF OBJECT_ID(N'dbo.FK_main_kh_hodashim') IS NULL
    ALTER TABLE dbo.main_kh WITH CHECK ADD CONSTRAINT FK_main_kh_hodashim FOREIGN KEY (month1) REFERENCES dbo.hodashim (month1);
GO
IF OBJECT_ID(N'dbo.dargot') IS NULL
    CREATE TABLE dbo.dargot (
        darga int NOT NULL CONSTRAINT PK_dargot PRIMARY KEY,
        shem_darga nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.dargot (darga, shem_darga)
SELECT v.darga, v.shem_darga
FROM (VALUES (1, N'מתלמד'), (2, N'עוזר'), (3, N'עובד זוטר'), (4, N'עובד'), (5, N'עובד בכיר'), (6, N'מומחה'), (7, N'מומחה בכיר'), (8, N'ראש צוות'), (9, N'מנהל מדור'), (10, N'מנהל מחלקה'), (11, N'מנהל אגף'), (12, N'הנהלה בכירה')) AS v (darga, shem_darga)
WHERE NOT EXISTS (SELECT 1 FROM dbo.dargot AS x WHERE x.darga = v.darga);
IF OBJECT_ID(N'dbo.FK_heskemim_dargot') IS NULL
    ALTER TABLE dbo.heskemim WITH CHECK ADD CONSTRAINT FK_heskemim_dargot FOREIGN KEY (darga) REFERENCES dbo.dargot (darga);
GO
IF OBJECT_ID(N'dbo.maarichim') IS NULL
    CREATE TABLE dbo.maarichim (
        maarich int NOT NULL CONSTRAINT PK_maarichim PRIMARY KEY,
        shem_maarich nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.maarichim (maarich, shem_maarich)
SELECT v.maarich, v.shem_maarich
FROM (VALUES (11, N'דנה כהן'), (21, N'יוסי לוי'), (31, N'נועה מזרחי'), (41, N'איתי פרץ'), (51, N'מיכל ביטון'), (61, N'אורי דהן'), (71, N'תמר שפירא'), (81, N'רון חדד')) AS v (maarich, shem_maarich)
WHERE NOT EXISTS (SELECT 1 FROM dbo.maarichim AS x WHERE x.maarich = v.maarich);
IF OBJECT_ID(N'dbo.FK_haarachot_maarichim') IS NULL
    ALTER TABLE dbo.haarachot WITH CHECK ADD CONSTRAINT FK_haarachot_maarichim FOREIGN KEY (maarich) REFERENCES dbo.maarichim (maarich);
GO
IF OBJECT_ID(N'dbo.manot') IS NULL
    CREATE TABLE dbo.manot (
        mispar_mana int NOT NULL CONSTRAINT PK_manot PRIMARY KEY,
        shem_mana nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.manot (mispar_mana, shem_mana)
SELECT DISTINCT o.mispar_mana, CONCAT(h.shem_hevra, N', ', m.shem_hodesh, N' ', o.year1)
FROM dbo.ofen_tashlum AS o JOIN dbo.hevrot AS h ON h.hevra = o.hevra JOIN dbo.hodashim AS m ON m.month1 = o.month1
WHERE NOT EXISTS (SELECT 1 FROM dbo.manot AS x WHERE x.mispar_mana = o.mispar_mana);
IF OBJECT_ID(N'dbo.FK_ofen_tashlum_manot') IS NULL
    ALTER TABLE dbo.ofen_tashlum WITH CHECK ADD CONSTRAINT FK_ofen_tashlum_manot FOREIGN KEY (mispar_mana) REFERENCES dbo.manot (mispar_mana);
GO
-- השמות בעברית. מחולל הדוחות קורא את שתי הטבלאות האלה כשהוא פותח את המסד.
IF OBJECT_ID(N'dbo.Table_dt') IS NULL
    CREATE TABLE dbo.Table_dt (
        tablename sysname NOT NULL CONSTRAINT PK_Table_dt PRIMARY KEY,
        tablealias nvarchar(100) NOT NULL,
        keycount int NOT NULL
    );
IF OBJECT_ID(N'dbo.Table_columns') IS NULL
    CREATE TABLE dbo.Table_columns (
        tablename sysname NOT NULL CONSTRAINT FK_Table_columns_Table_dt REFERENCES dbo.Table_dt (tablename),
        columnname sysname NOT NULL,
        [index] int NOT NULL,
        columnalias nvarchar(100) NOT NULL,
        CONSTRAINT PK_Table_columns PRIMARY KEY (tablename, columnname)
    );
GO
-- שורה שכבר קיימת לא משתנה, ולכן אפשר להריץ שוב אחרי שעורכים שמות.
INSERT INTO dbo.Table_dt (tablename, tablealias, keycount)
SELECT v.tablename, v.tablealias, v.keycount
FROM (VALUES
    (N'hevrot', N'חברות', 1),
    (N'sniffim', N'סניפים', 1),
    (N'mahlakot', N'מחלקות', 1),
    (N'hodashim', N'חודשים', 1),
    (N'dargot', N'דרגות', 1),
    (N'maarichim', N'מעריכים', 1),
    (N'manot', N'מנות תשלום', 1),
    (N'main_kh', N'טבלה ראשית', 4),
    (N'pratim', N'פרטים אישיים', 4),
    (N'tashlumim', N'תשלומים', 4),
    (N'nikuyim', N'ניכויים', 4),
    (N'mas_hachnasa', N'מס הכנסה', 4),
    (N'bituah_leumi', N'ביטוח לאומי', 4),
    (N'bituah_briut', N'ביטוח בריאות', 4),
    (N'pensia', N'פנסיה', 4),
    (N'keren_hishtalmut', N'קרן השתלמות', 4),
    (N'nochahut', N'נוכחות', 4),
    (N'shaot_nosafot', N'שעות נוספות', 4),
    (N'hufsha', N'חופשה', 4),
    (N'mahala', N'מחלה', 4),
    (N'havraa', N'הבראה', 4),
    (N'nesiot', N'נסיעות', 4),
    (N'halvaot', N'הלוואות', 4),
    (N'ofen_tashlum', N'אופן תשלום', 4),
    (N'alut_maavid', N'עלות מעביד', 4),
    (N'haarachot', N'הערכות עובד', 4),
    (N'heskemim', N'הסכמי עבודה', 4)
) AS v (tablename, tablealias, keycount)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Table_dt AS d WHERE d.tablename = v.tablename);
INSERT INTO dbo.Table_columns (tablename, columnname, [index], columnalias)
SELECT v.tablename, v.columnname, v.[index], v.columnalias
FROM (VALUES
    (N'hevrot', N'hevra', 1, N'חברה'),
    (N'hevrot', N'shem_hevra', 2, N'שם החברה'),
    (N'sniffim', N'sniff', 1, N'סניף'),
    (N'sniffim', N'shem_sniff', 2, N'שם הסניף'),
    (N'mahlakot', N'mahlaka', 1, N'מחלקה'),
    (N'mahlakot', N'shem_mahlaka', 2, N'שם המחלקה'),
    (N'hodashim', N'month1', 1, N'חודש'),
    (N'hodashim', N'shem_hodesh', 2, N'שם החודש'),
    (N'dargot', N'darga', 1, N'דרגה'),
    (N'dargot', N'shem_darga', 2, N'שם הדרגה'),
    (N'maarichim', N'maarich', 1, N'מספר המעריך'),
    (N'maarichim', N'shem_maarich', 2, N'שם המעריך'),
    (N'manot', N'mispar_mana', 1, N'מספר מנה'),
    (N'manot', N'shem_mana', 2, N'תיאור המנה'),
    (N'main_kh', N'hevra', 1, N'חברה'),
    (N'main_kh', N'year1', 2, N'שנה'),
    (N'main_kh', N'month1', 3, N'חודש'),
    (N'main_kh', N'oved', 4, N'מספר עובד'),
    (N'main_kh', N'shem_prati', 5, N'שם פרטי'),
    (N'main_kh', N'shem_mishpaha', 6, N'שם משפחה'),
    (N'main_kh', N'sniff', 7, N'סניף'),
    (N'main_kh', N'mahlaka', 8, N'מחלקה'),
    (N'main_kh', N'ahuz_misra', 9, N'אחוז משרה'),
    (N'main_kh', N'taarich_tashlum', 10, N'תאריך תשלום'),
    (N'main_kh', N'bruto', 11, N'ברוטו'),
    (N'main_kh', N'nikuyim', 12, N'סך ניכויים'),
    (N'main_kh', N'neto', 13, N'נטו'),
    (N'pratim', N'hevra', 1, N'חברה'),
    (N'pratim', N'year1', 2, N'שנה'),
    (N'pratim', N'month1', 3, N'חודש'),
    (N'pratim', N'oved', 4, N'מספר עובד'),
    (N'pratim', N'taarich_leida', 5, N'תאריך לידה'),
    (N'pratim', N'taarich_avoda', 6, N'תחילת עבודה'),
    (N'pratim', N'ir', 7, N'עיר'),
    (N'pratim', N'matzav_mishpahti', 8, N'מצב משפחתי'),
    (N'pratim', N'yeladim', 9, N'מספר ילדים'),
    (N'tashlumim', N'hevra', 1, N'חברה'),
    (N'tashlumim', N'year1', 2, N'שנה'),
    (N'tashlumim', N'month1', 3, N'חודש'),
    (N'tashlumim', N'oved', 4, N'מספר עובד'),
    (N'tashlumim', N'sachar_yesod', 5, N'שכר יסוד'),
    (N'tashlumim', N'nosafot', 6, N'שעות נוספות'),
    (N'tashlumim', N'bonus', 7, N'בונוס'),
    (N'tashlumim', N'nesiot', 8, N'נסיעות'),
    (N'tashlumim', N'havraa', 9, N'הבראה'),
    (N'tashlumim', N'sach_tashlumim', 10, N'סך תשלומים'),
    (N'nikuyim', N'hevra', 1, N'חברה'),
    (N'nikuyim', N'year1', 2, N'שנה'),
    (N'nikuyim', N'month1', 3, N'חודש'),
    (N'nikuyim', N'oved', 4, N'מספר עובד'),
    (N'nikuyim', N'mas', 5, N'מס הכנסה'),
    (N'nikuyim', N'leumi', 6, N'ביטוח לאומי'),
    (N'nikuyim', N'briut', 7, N'ביטוח בריאות'),
    (N'nikuyim', N'pensia', 8, N'פנסיה'),
    (N'nikuyim', N'hishtalmut', 9, N'קרן השתלמות'),
    (N'nikuyim', N'halvaa', 10, N'החזר הלוואה'),
    (N'nikuyim', N'sach_nikuyim', 11, N'סך ניכויים'),
    (N'mas_hachnasa', N'hevra', 1, N'חברה'),
    (N'mas_hachnasa', N'year1', 2, N'שנה'),
    (N'mas_hachnasa', N'month1', 3, N'חודש'),
    (N'mas_hachnasa', N'oved', 4, N'מספר עובד'),
    (N'mas_hachnasa', N'nekudot_zikui', 5, N'נקודות זיכוי'),
    (N'mas_hachnasa', N'sachar_hayav', 6, N'שכר חייב במס'),
    (N'mas_hachnasa', N'ahuz_mas', 7, N'אחוז מס'),
    (N'mas_hachnasa', N'mas', 8, N'מס שנוכה'),
    (N'bituah_leumi', N'hevra', 1, N'חברה'),
    (N'bituah_leumi', N'year1', 2, N'שנה'),
    (N'bituah_leumi', N'month1', 3, N'חודש'),
    (N'bituah_leumi', N'oved', 4, N'מספר עובד'),
    (N'bituah_leumi', N'sachar_mevutah', 5, N'שכר מבוטח'),
    (N'bituah_leumi', N'helek_oved', 6, N'חלק העובד'),
    (N'bituah_leumi', N'helek_maavid', 7, N'חלק המעביד'),
    (N'bituah_briut', N'hevra', 1, N'חברה'),
    (N'bituah_briut', N'year1', 2, N'שנה'),
    (N'bituah_briut', N'month1', 3, N'חודש'),
    (N'bituah_briut', N'oved', 4, N'מספר עובד'),
    (N'bituah_briut', N'kupat_holim', 5, N'קופת חולים'),
    (N'bituah_briut', N'sachar_mevutah', 6, N'שכר מבוטח'),
    (N'bituah_briut', N'sachum', 7, N'סכום'),
    (N'pensia', N'hevra', 1, N'חברה'),
    (N'pensia', N'year1', 2, N'שנה'),
    (N'pensia', N'month1', 3, N'חודש'),
    (N'pensia', N'oved', 4, N'מספר עובד'),
    (N'pensia', N'shem_kupa', 5, N'שם הקופה'),
    (N'pensia', N'sachar_kovea', 6, N'שכר קובע'),
    (N'pensia', N'helek_oved', 7, N'חלק העובד'),
    (N'pensia', N'helek_maavid', 8, N'חלק המעביד'),
    (N'pensia', N'pitzuim', 9, N'פיצויים'),
    (N'keren_hishtalmut', N'hevra', 1, N'חברה'),
    (N'keren_hishtalmut', N'year1', 2, N'שנה'),
    (N'keren_hishtalmut', N'month1', 3, N'חודש'),
    (N'keren_hishtalmut', N'oved', 4, N'מספר עובד'),
    (N'keren_hishtalmut', N'zakai', 5, N'זכאי'),
    (N'keren_hishtalmut', N'helek_oved', 6, N'חלק העובד'),
    (N'keren_hishtalmut', N'helek_maavid', 7, N'חלק המעביד'),
    (N'nochahut', N'hevra', 1, N'חברה'),
    (N'nochahut', N'year1', 2, N'שנה'),
    (N'nochahut', N'month1', 3, N'חודש'),
    (N'nochahut', N'oved', 4, N'מספר עובד'),
    (N'nochahut', N'yemei_avoda', 5, N'ימי עבודה בחודש'),
    (N'nochahut', N'yemei_hufsha', 6, N'ימי חופשה'),
    (N'nochahut', N'yemei_mahala', 7, N'ימי מחלה'),
    (N'nochahut', N'yemei_nochahut', 8, N'ימי נוכחות'),
    (N'nochahut', N'shaot', 9, N'שעות עבודה'),
    (N'shaot_nosafot', N'hevra', 1, N'חברה'),
    (N'shaot_nosafot', N'year1', 2, N'שנה'),
    (N'shaot_nosafot', N'month1', 3, N'חודש'),
    (N'shaot_nosafot', N'oved', 4, N'מספר עובד'),
    (N'shaot_nosafot', N'shaot_125', 5, N'שעות 125%'),
    (N'shaot_nosafot', N'shaot_150', 6, N'שעות 150%'),
    (N'shaot_nosafot', N'taarif', 7, N'תעריף לשעה'),
    (N'shaot_nosafot', N'sachum', 8, N'סכום'),
    (N'hufsha', N'hevra', 1, N'חברה'),
    (N'hufsha', N'year1', 2, N'שנה'),
    (N'hufsha', N'month1', 3, N'חודש'),
    (N'hufsha', N'oved', 4, N'מספר עובד'),
    (N'hufsha', N'yitra_kodemet', 5, N'יתרה קודמת'),
    (N'hufsha', N'zikui', 6, N'ימים שנצברו'),
    (N'hufsha', N'nitzul', 7, N'ימים שנוצלו'),
    (N'hufsha', N'yitra', 8, N'יתרה'),
    (N'mahala', N'hevra', 1, N'חברה'),
    (N'mahala', N'year1', 2, N'שנה'),
    (N'mahala', N'month1', 3, N'חודש'),
    (N'mahala', N'oved', 4, N'מספר עובד'),
    (N'mahala', N'yitra_kodemet', 5, N'יתרה קודמת'),
    (N'mahala', N'zikui', 6, N'ימים שנצברו'),
    (N'mahala', N'nitzul', 7, N'ימים שנוצלו'),
    (N'mahala', N'yitra', 8, N'יתרה'),
    (N'havraa', N'hevra', 1, N'חברה'),
    (N'havraa', N'year1', 2, N'שנה'),
    (N'havraa', N'month1', 3, N'חודש'),
    (N'havraa', N'oved', 4, N'מספר עובד'),
    (N'havraa', N'yemei_zakaut', 5, N'ימי זכאות'),
    (N'havraa', N'taarif', 6, N'תעריף ליום'),
    (N'havraa', N'sachum', 7, N'סכום ששולם'),
    (N'nesiot', N'hevra', 1, N'חברה'),
    (N'nesiot', N'year1', 2, N'שנה'),
    (N'nesiot', N'month1', 3, N'חודש'),
    (N'nesiot', N'oved', 4, N'מספר עובד'),
    (N'nesiot', N'merhak_km', 5, N'מרחק בק"מ'),
    (N'nesiot', N'emtzai', 6, N'אמצעי הגעה'),
    (N'nesiot', N'yamim', 7, N'ימים לתשלום'),
    (N'nesiot', N'sachum', 8, N'סכום'),
    (N'halvaot', N'hevra', 1, N'חברה'),
    (N'halvaot', N'year1', 2, N'שנה'),
    (N'halvaot', N'month1', 3, N'חודש'),
    (N'halvaot', N'oved', 4, N'מספר עובד'),
    (N'halvaot', N'sachum_halvaa', 5, N'סכום ההלוואה'),
    (N'halvaot', N'tashlum_mispar', 6, N'מספר התשלום'),
    (N'halvaot', N'hehzer', 7, N'החזר חודשי'),
    (N'halvaot', N'yitra', 8, N'יתרה להחזר'),
    (N'ofen_tashlum', N'hevra', 1, N'חברה'),
    (N'ofen_tashlum', N'year1', 2, N'שנה'),
    (N'ofen_tashlum', N'month1', 3, N'חודש'),
    (N'ofen_tashlum', N'oved', 4, N'מספר עובד'),
    (N'ofen_tashlum', N'ofen', 5, N'אופן תשלום'),
    (N'ofen_tashlum', N'mispar_mana', 6, N'מספר מנה'),
    (N'ofen_tashlum', N'shulam', 7, N'שולם'),
    (N'ofen_tashlum', N'sachum', 8, N'סכום לתשלום'),
    (N'alut_maavid', N'hevra', 1, N'חברה'),
    (N'alut_maavid', N'year1', 2, N'שנה'),
    (N'alut_maavid', N'month1', 3, N'חודש'),
    (N'alut_maavid', N'oved', 4, N'מספר עובד'),
    (N'alut_maavid', N'bruto', 5, N'ברוטו'),
    (N'alut_maavid', N'leumi', 6, N'ביטוח לאומי מעביד'),
    (N'alut_maavid', N'pensia', 7, N'פנסיה ופיצויים'),
    (N'alut_maavid', N'hishtalmut', 8, N'קרן השתלמות'),
    (N'alut_maavid', N'sach_alut', 9, N'סך עלות'),
    (N'haarachot', N'hevra', 1, N'חברה'),
    (N'haarachot', N'year1', 2, N'שנה'),
    (N'haarachot', N'month1', 3, N'חודש'),
    (N'haarachot', N'oved', 4, N'מספר עובד'),
    (N'haarachot', N'tziyun', 5, N'ציון'),
    (N'haarachot', N'maarich', 6, N'מספר המעריך'),
    (N'haarachot', N'heara', 7, N'הערה'),
    (N'heskemim', N'hevra', 1, N'חברה'),
    (N'heskemim', N'year1', 2, N'שנה'),
    (N'heskemim', N'month1', 3, N'חודש'),
    (N'heskemim', N'oved', 4, N'מספר עובד'),
    (N'heskemim', N'tafkid', 5, N'תפקיד'),
    (N'heskemim', N'sug_heskem', 6, N'סוג הסכם'),
    (N'heskemim', N'darga', 7, N'דרגה'),
    (N'heskemim', N'vetek', 8, N'ותק בשנים')
) AS v (tablename, columnname, [index], columnalias)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Table_columns AS c WHERE c.tablename = v.tablename AND c.columnname = v.columnname);
GO
SELECT t.name AS TableName, SUM(p.rows) AS [Rows] FROM sys.tables AS t JOIN sys.partitions AS p ON p.object_id = t.object_id AND p.index_id IN (0, 1) GROUP BY t.name ORDER BY t.name;
GO
SET NOEXEC OFF;
