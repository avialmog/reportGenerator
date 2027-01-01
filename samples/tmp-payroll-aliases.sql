-- מוסיף את hevrot (חברות), טבלאות שמות לקודים, Table_dt ו-Table_columns למסד ReportDemoPayroll שכבר קיים. ב-20 הטבלאות רק שמונה עמודות טקסט, כמו עיר ותפקיד, מוחלפות בקוד. מה שכבר קיים לא נוסף שוב.
-- מי שיוצר את המסד מחדש עם demo-payroll.sql לא צריך את הקובץ הזה.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_ID(N'ReportDemoPayroll') IS NULL
BEGIN
    RAISERROR(N'המסד ReportDemoPayroll לא קיים. יש להריץ קודם את demo-payroll.sql.', 16, 1);
    SET NOEXEC ON;
END
GO
USE ReportDemoPayroll;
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
IF OBJECT_ID(N'dbo.arim') IS NULL
    CREATE TABLE dbo.arim (
        ir int NOT NULL CONSTRAINT PK_arim PRIMARY KEY,
        shem_ir nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.arim (ir, shem_ir)
SELECT v.ir, v.shem_ir
FROM (VALUES (1, N'תל אביב'), (2, N'ירושלים'), (3, N'חיפה'), (4, N'באר שבע'), (5, N'רחובות'), (6, N'נתניה'), (7, N'אשדוד'), (8, N'מודיעין'), (9, N'רמלה'), (10, N'עפולה'), (11, N'אילת'), (12, N'נצרת')) AS v (ir, shem_ir)
WHERE NOT EXISTS (SELECT 1 FROM dbo.arim AS x WHERE x.ir = v.ir);
-- העמודה ir ב-pratim הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.pratim') AND name = N'ir' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.arim (ir, shem_ir)
        SELECT (SELECT MAX(ir) FROM dbo.arim) + ROW_NUMBER() OVER (ORDER BY v.ir), v.ir
        FROM (SELECT DISTINCT ir FROM dbo.pratim) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.arim AS x WHERE x.shem_ir = v.ir);');
    EXEC (N'UPDATE s SET ir = CONVERT(nvarchar(20), (SELECT MIN(x.ir) FROM dbo.arim AS x WHERE x.shem_ir = s.ir)) FROM dbo.pratim AS s;');
    EXEC (N'ALTER TABLE dbo.pratim ALTER COLUMN ir int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_pratim_arim') IS NULL
    ALTER TABLE dbo.pratim WITH CHECK ADD CONSTRAINT FK_pratim_arim FOREIGN KEY (ir) REFERENCES dbo.arim (ir);
GO
IF OBJECT_ID(N'dbo.matzavei_mishpaha') IS NULL
    CREATE TABLE dbo.matzavei_mishpaha (
        matzav_mishpahti int NOT NULL CONSTRAINT PK_matzavei_mishpaha PRIMARY KEY,
        shem_matzav nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.matzavei_mishpaha (matzav_mishpahti, shem_matzav)
SELECT v.matzav_mishpahti, v.shem_matzav
FROM (VALUES (1, N'רווק'), (2, N'נשוי'), (3, N'גרוש'), (4, N'אלמן')) AS v (matzav_mishpahti, shem_matzav)
WHERE NOT EXISTS (SELECT 1 FROM dbo.matzavei_mishpaha AS x WHERE x.matzav_mishpahti = v.matzav_mishpahti);
-- העמודה matzav_mishpahti ב-pratim הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.pratim') AND name = N'matzav_mishpahti' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.matzavei_mishpaha (matzav_mishpahti, shem_matzav)
        SELECT (SELECT MAX(matzav_mishpahti) FROM dbo.matzavei_mishpaha) + ROW_NUMBER() OVER (ORDER BY v.matzav_mishpahti), v.matzav_mishpahti
        FROM (SELECT DISTINCT matzav_mishpahti FROM dbo.pratim) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.matzavei_mishpaha AS x WHERE x.shem_matzav = v.matzav_mishpahti);');
    EXEC (N'UPDATE s SET matzav_mishpahti = CONVERT(nvarchar(20), (SELECT MIN(x.matzav_mishpahti) FROM dbo.matzavei_mishpaha AS x WHERE x.shem_matzav = s.matzav_mishpahti)) FROM dbo.pratim AS s;');
    EXEC (N'ALTER TABLE dbo.pratim ALTER COLUMN matzav_mishpahti int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_pratim_matzavei_mishpaha') IS NULL
    ALTER TABLE dbo.pratim WITH CHECK ADD CONSTRAINT FK_pratim_matzavei_mishpaha FOREIGN KEY (matzav_mishpahti) REFERENCES dbo.matzavei_mishpaha (matzav_mishpahti);
GO
IF OBJECT_ID(N'dbo.kupot_holim') IS NULL
    CREATE TABLE dbo.kupot_holim (
        kupat_holim int NOT NULL CONSTRAINT PK_kupot_holim PRIMARY KEY,
        shem_kupat_holim nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.kupot_holim (kupat_holim, shem_kupat_holim)
SELECT v.kupat_holim, v.shem_kupat_holim
FROM (VALUES (1, N'קופה א'), (2, N'קופה ב'), (3, N'קופה ג'), (4, N'קופה ד')) AS v (kupat_holim, shem_kupat_holim)
WHERE NOT EXISTS (SELECT 1 FROM dbo.kupot_holim AS x WHERE x.kupat_holim = v.kupat_holim);
-- העמודה kupat_holim ב-bituah_briut הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.bituah_briut') AND name = N'kupat_holim' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.kupot_holim (kupat_holim, shem_kupat_holim)
        SELECT (SELECT MAX(kupat_holim) FROM dbo.kupot_holim) + ROW_NUMBER() OVER (ORDER BY v.kupat_holim), v.kupat_holim
        FROM (SELECT DISTINCT kupat_holim FROM dbo.bituah_briut) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.kupot_holim AS x WHERE x.shem_kupat_holim = v.kupat_holim);');
    EXEC (N'UPDATE s SET kupat_holim = CONVERT(nvarchar(20), (SELECT MIN(x.kupat_holim) FROM dbo.kupot_holim AS x WHERE x.shem_kupat_holim = s.kupat_holim)) FROM dbo.bituah_briut AS s;');
    EXEC (N'ALTER TABLE dbo.bituah_briut ALTER COLUMN kupat_holim int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_bituah_briut_kupot_holim') IS NULL
    ALTER TABLE dbo.bituah_briut WITH CHECK ADD CONSTRAINT FK_bituah_briut_kupot_holim FOREIGN KEY (kupat_holim) REFERENCES dbo.kupot_holim (kupat_holim);
GO
IF OBJECT_ID(N'dbo.kupot_pensia') IS NULL
    CREATE TABLE dbo.kupot_pensia (
        kupa int NOT NULL CONSTRAINT PK_kupot_pensia PRIMARY KEY,
        shem_kupa nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.kupot_pensia (kupa, shem_kupa)
SELECT v.kupa, v.shem_kupa
FROM (VALUES (1, N'קרן אלון'), (2, N'קרן ברוש'), (3, N'קרן גפן'), (4, N'קרן דקל'), (5, N'קרן הדר')) AS v (kupa, shem_kupa)
WHERE NOT EXISTS (SELECT 1 FROM dbo.kupot_pensia AS x WHERE x.kupa = v.kupa);
-- העמודה shem_kupa ב-pensia הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.pensia') AND name = N'shem_kupa' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.kupot_pensia (kupa, shem_kupa)
        SELECT (SELECT MAX(kupa) FROM dbo.kupot_pensia) + ROW_NUMBER() OVER (ORDER BY v.shem_kupa), v.shem_kupa
        FROM (SELECT DISTINCT shem_kupa FROM dbo.pensia) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.kupot_pensia AS x WHERE x.shem_kupa = v.shem_kupa);');
    EXEC (N'UPDATE s SET shem_kupa = CONVERT(nvarchar(20), (SELECT MIN(x.kupa) FROM dbo.kupot_pensia AS x WHERE x.shem_kupa = s.shem_kupa)) FROM dbo.pensia AS s;');
    EXEC (N'ALTER TABLE dbo.pensia ALTER COLUMN shem_kupa int NOT NULL;');
    EXEC sys.sp_rename N'dbo.pensia.shem_kupa', N'kupa', N'COLUMN';
    IF OBJECT_ID(N'dbo.Table_columns') IS NOT NULL EXEC (N'DELETE FROM dbo.Table_columns WHERE tablename = N''pensia'' AND columnname = N''shem_kupa'';');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_pensia_kupot_pensia') IS NULL
    ALTER TABLE dbo.pensia WITH CHECK ADD CONSTRAINT FK_pensia_kupot_pensia FOREIGN KEY (kupa) REFERENCES dbo.kupot_pensia (kupa);
GO
IF OBJECT_ID(N'dbo.emtzaei_hagaa') IS NULL
    CREATE TABLE dbo.emtzaei_hagaa (
        emtzai int NOT NULL CONSTRAINT PK_emtzaei_hagaa PRIMARY KEY,
        shem_emtzai nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.emtzaei_hagaa (emtzai, shem_emtzai)
SELECT v.emtzai, v.shem_emtzai
FROM (VALUES (1, N'רכב'), (2, N'אוטובוס'), (3, N'רכבת'), (4, N'אופניים')) AS v (emtzai, shem_emtzai)
WHERE NOT EXISTS (SELECT 1 FROM dbo.emtzaei_hagaa AS x WHERE x.emtzai = v.emtzai);
-- העמודה emtzai ב-nesiot הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.nesiot') AND name = N'emtzai' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.emtzaei_hagaa (emtzai, shem_emtzai)
        SELECT (SELECT MAX(emtzai) FROM dbo.emtzaei_hagaa) + ROW_NUMBER() OVER (ORDER BY v.emtzai), v.emtzai
        FROM (SELECT DISTINCT emtzai FROM dbo.nesiot) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.emtzaei_hagaa AS x WHERE x.shem_emtzai = v.emtzai);');
    EXEC (N'UPDATE s SET emtzai = CONVERT(nvarchar(20), (SELECT MIN(x.emtzai) FROM dbo.emtzaei_hagaa AS x WHERE x.shem_emtzai = s.emtzai)) FROM dbo.nesiot AS s;');
    EXEC (N'ALTER TABLE dbo.nesiot ALTER COLUMN emtzai int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_nesiot_emtzaei_hagaa') IS NULL
    ALTER TABLE dbo.nesiot WITH CHECK ADD CONSTRAINT FK_nesiot_emtzaei_hagaa FOREIGN KEY (emtzai) REFERENCES dbo.emtzaei_hagaa (emtzai);
GO
IF OBJECT_ID(N'dbo.ofanei_tashlum') IS NULL
    CREATE TABLE dbo.ofanei_tashlum (
        ofen int NOT NULL CONSTRAINT PK_ofanei_tashlum PRIMARY KEY,
        shem_ofen nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.ofanei_tashlum (ofen, shem_ofen)
SELECT v.ofen, v.shem_ofen
FROM (VALUES (1, N'העברה בנקאית'), (2, N'המחאה')) AS v (ofen, shem_ofen)
WHERE NOT EXISTS (SELECT 1 FROM dbo.ofanei_tashlum AS x WHERE x.ofen = v.ofen);
-- העמודה ofen ב-ofen_tashlum הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ofen_tashlum') AND name = N'ofen' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.ofanei_tashlum (ofen, shem_ofen)
        SELECT (SELECT MAX(ofen) FROM dbo.ofanei_tashlum) + ROW_NUMBER() OVER (ORDER BY v.ofen), v.ofen
        FROM (SELECT DISTINCT ofen FROM dbo.ofen_tashlum) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.ofanei_tashlum AS x WHERE x.shem_ofen = v.ofen);');
    EXEC (N'UPDATE s SET ofen = CONVERT(nvarchar(20), (SELECT MIN(x.ofen) FROM dbo.ofanei_tashlum AS x WHERE x.shem_ofen = s.ofen)) FROM dbo.ofen_tashlum AS s;');
    EXEC (N'ALTER TABLE dbo.ofen_tashlum ALTER COLUMN ofen int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_ofen_tashlum_ofanei_tashlum') IS NULL
    ALTER TABLE dbo.ofen_tashlum WITH CHECK ADD CONSTRAINT FK_ofen_tashlum_ofanei_tashlum FOREIGN KEY (ofen) REFERENCES dbo.ofanei_tashlum (ofen);
GO
IF OBJECT_ID(N'dbo.tafkidim') IS NULL
    CREATE TABLE dbo.tafkidim (
        tafkid int NOT NULL CONSTRAINT PK_tafkidim PRIMARY KEY,
        shem_tafkid nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.tafkidim (tafkid, shem_tafkid)
SELECT v.tafkid, v.shem_tafkid
FROM (VALUES (1, N'מתכנת'), (2, N'חשב שכר'), (3, N'נציג שירות'), (4, N'מנהל צוות'), (5, N'מחסנאי'), (6, N'אנליסט'), (7, N'מנהל חשבונות'), (8, N'איש מכירות'), (9, N'טכנאי'), (10, N'מזכיר')) AS v (tafkid, shem_tafkid)
WHERE NOT EXISTS (SELECT 1 FROM dbo.tafkidim AS x WHERE x.tafkid = v.tafkid);
-- העמודה tafkid ב-heskemim הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.heskemim') AND name = N'tafkid' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.tafkidim (tafkid, shem_tafkid)
        SELECT (SELECT MAX(tafkid) FROM dbo.tafkidim) + ROW_NUMBER() OVER (ORDER BY v.tafkid), v.tafkid
        FROM (SELECT DISTINCT tafkid FROM dbo.heskemim) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.tafkidim AS x WHERE x.shem_tafkid = v.tafkid);');
    EXEC (N'UPDATE s SET tafkid = CONVERT(nvarchar(20), (SELECT MIN(x.tafkid) FROM dbo.tafkidim AS x WHERE x.shem_tafkid = s.tafkid)) FROM dbo.heskemim AS s;');
    EXEC (N'ALTER TABLE dbo.heskemim ALTER COLUMN tafkid int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_heskemim_tafkidim') IS NULL
    ALTER TABLE dbo.heskemim WITH CHECK ADD CONSTRAINT FK_heskemim_tafkidim FOREIGN KEY (tafkid) REFERENCES dbo.tafkidim (tafkid);
GO
IF OBJECT_ID(N'dbo.sugei_heskem') IS NULL
    CREATE TABLE dbo.sugei_heskem (
        sug_heskem int NOT NULL CONSTRAINT PK_sugei_heskem PRIMARY KEY,
        shem_sug_heskem nvarchar(100) NOT NULL
    );
GO
INSERT INTO dbo.sugei_heskem (sug_heskem, shem_sug_heskem)
SELECT v.sug_heskem, v.shem_sug_heskem
FROM (VALUES (1, N'חודשי'), (2, N'שעתי'), (3, N'גלובלי')) AS v (sug_heskem, shem_sug_heskem)
WHERE NOT EXISTS (SELECT 1 FROM dbo.sugei_heskem AS x WHERE x.sug_heskem = v.sug_heskem);
-- העמודה sug_heskem ב-heskemim הייתה טקסט. הטקסט מוחלף בקוד, וערך שלא נמצא ברשימה מקבל קוד חדש.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.heskemim') AND name = N'sug_heskem' AND system_type_id = TYPE_ID(N'nvarchar'))
BEGIN
    BEGIN TRANSACTION;
    EXEC (N'INSERT INTO dbo.sugei_heskem (sug_heskem, shem_sug_heskem)
        SELECT (SELECT MAX(sug_heskem) FROM dbo.sugei_heskem) + ROW_NUMBER() OVER (ORDER BY v.sug_heskem), v.sug_heskem
        FROM (SELECT DISTINCT sug_heskem FROM dbo.heskemim) AS v WHERE NOT EXISTS (SELECT 1 FROM dbo.sugei_heskem AS x WHERE x.shem_sug_heskem = v.sug_heskem);');
    EXEC (N'UPDATE s SET sug_heskem = CONVERT(nvarchar(20), (SELECT MIN(x.sug_heskem) FROM dbo.sugei_heskem AS x WHERE x.shem_sug_heskem = s.sug_heskem)) FROM dbo.heskemim AS s;');
    EXEC (N'ALTER TABLE dbo.heskemim ALTER COLUMN sug_heskem int NOT NULL;');
    COMMIT;
END
GO
IF OBJECT_ID(N'dbo.FK_heskemim_sugei_heskem') IS NULL
    ALTER TABLE dbo.heskemim WITH CHECK ADD CONSTRAINT FK_heskemim_sugei_heskem FOREIGN KEY (sug_heskem) REFERENCES dbo.sugei_heskem (sug_heskem);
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
    (N'arim', N'ערים', 1),
    (N'matzavei_mishpaha', N'מצבים משפחתיים', 1),
    (N'kupot_holim', N'קופות חולים', 1),
    (N'kupot_pensia', N'קופות פנסיה', 1),
    (N'emtzaei_hagaa', N'אמצעי הגעה', 1),
    (N'ofanei_tashlum', N'אופני תשלום', 1),
    (N'tafkidim', N'תפקידים', 1),
    (N'sugei_heskem', N'סוגי הסכם', 1),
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
    (N'arim', N'ir', 1, N'עיר'),
    (N'arim', N'shem_ir', 2, N'שם העיר'),
    (N'matzavei_mishpaha', N'matzav_mishpahti', 1, N'מצב משפחתי'),
    (N'matzavei_mishpaha', N'shem_matzav', 2, N'שם המצב המשפחתי'),
    (N'kupot_holim', N'kupat_holim', 1, N'קופת חולים'),
    (N'kupot_holim', N'shem_kupat_holim', 2, N'שם קופת החולים'),
    (N'kupot_pensia', N'kupa', 1, N'קופת פנסיה'),
    (N'kupot_pensia', N'shem_kupa', 2, N'שם הקופה'),
    (N'emtzaei_hagaa', N'emtzai', 1, N'אמצעי הגעה'),
    (N'emtzaei_hagaa', N'shem_emtzai', 2, N'שם אמצעי ההגעה'),
    (N'ofanei_tashlum', N'ofen', 1, N'אופן תשלום'),
    (N'ofanei_tashlum', N'shem_ofen', 2, N'שם אופן התשלום'),
    (N'tafkidim', N'tafkid', 1, N'תפקיד'),
    (N'tafkidim', N'shem_tafkid', 2, N'שם התפקיד'),
    (N'sugei_heskem', N'sug_heskem', 1, N'סוג הסכם'),
    (N'sugei_heskem', N'shem_sug_heskem', 2, N'שם סוג ההסכם'),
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
    (N'pensia', N'kupa', 5, N'קופת פנסיה'),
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
SELECT d.tablename, d.tablealias, d.keycount, COUNT(*) AS columns_count FROM dbo.Table_dt AS d JOIN dbo.Table_columns AS c ON c.tablename = d.tablename GROUP BY d.tablename, d.tablealias, d.keycount ORDER BY d.tablename;
GO
SET NOEXEC OFF;
