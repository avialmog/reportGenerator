-- מסד נתונים לדוגמה למחולל הדוחות. הסקריפט יוצר מסד חדש בשם ReportDemo, ונעצר אם הוא כבר קיים.
IF DB_ID(N'ReportDemo') IS NOT NULL BEGIN; THROW 50000, N'ReportDemo already exists.', 1; END;
CREATE DATABASE ReportDemo;
GO
USE ReportDemo;
GO
CREATE TABLE dbo.Customers (CustomerId int NOT NULL PRIMARY KEY, Name nvarchar(100) NOT NULL, City nvarchar(50) NULL, IsActive bit NOT NULL);
CREATE TABLE dbo.Employees (EmployeeId int NOT NULL PRIMARY KEY, FullName nvarchar(100) NOT NULL);
CREATE TABLE dbo.Categories (CategoryId int NOT NULL PRIMARY KEY, CategoryName nvarchar(50) NOT NULL);
CREATE TABLE dbo.Products (ProductId int NOT NULL PRIMARY KEY, ProductName nvarchar(100) NOT NULL, CategoryId int NOT NULL CONSTRAINT FK_Products_Categories REFERENCES dbo.Categories, Price decimal(10, 2) NOT NULL);
CREATE TABLE dbo.Orders (OrderId int NOT NULL PRIMARY KEY, OrderDate datetime2(0) NOT NULL,
    CustomerId int NOT NULL CONSTRAINT FK_Orders_Customers REFERENCES dbo.Customers,
    CreatedBy int NOT NULL CONSTRAINT FK_Orders_CreatedBy REFERENCES dbo.Employees,
    ApprovedBy int NULL CONSTRAINT FK_Orders_ApprovedBy REFERENCES dbo.Employees);
CREATE TABLE dbo.OrderLines (OrderId int NOT NULL CONSTRAINT FK_OrderLines_Orders REFERENCES dbo.Orders, LineNumber int NOT NULL,
    ProductId int NOT NULL CONSTRAINT FK_OrderLines_Products REFERENCES dbo.Products, Quantity int NOT NULL, LineTotal decimal(12, 2) NOT NULL, PRIMARY KEY (OrderId, LineNumber));
CREATE TABLE dbo.Payments (PaymentId int NOT NULL PRIMARY KEY, OrderId int NOT NULL CONSTRAINT FK_Payments_Orders REFERENCES dbo.Orders, Amount decimal(12, 2) NOT NULL, PaidAt date NOT NULL);
-- Period הוא חודש (202612) ו-ApprovedOn הוא תאריך מלא (20261130), שניהם כמספר
CREATE TABLE dbo.MonthlyTargets (Period int NOT NULL, CategoryId int NOT NULL CONSTRAINT FK_MonthlyTargets_Categories REFERENCES dbo.Categories, ApprovedOn int NOT NULL, Target decimal(12, 2) NOT NULL, PRIMARY KEY (Period, CategoryId));
CREATE TABLE dbo.CityRegions (CityName nvarchar(50) NOT NULL PRIMARY KEY, Region nvarchar(50) NOT NULL); -- בכוונה בלי מפתח זר: לקישור ידני
GO
INSERT dbo.Customers VALUES (1, N'אורן ובניו', N'חיפה', 1), (2, N'גלים שיווק', N'תל אביב', 1), (3, N'נגב טכנולוגיות', N'באר שבע', 1), (4, N'לקוח בלי הזמנות', NULL, 0);
INSERT dbo.Employees VALUES (1, N'דנה לוי'), (2, N'יוסי כהן'), (3, N'מאיה פרץ');
INSERT dbo.Categories VALUES (1, N'ריהוט'), (2, N'מחשוב');
INSERT dbo.Products VALUES (1, N'שולחן', 1, 850.00), (2, N'כיסא', 1, 320.50), (3, N'מסך 27"', 2, 990.00), (4, N'מקלדת', 2, 149.90);
INSERT dbo.Orders VALUES (101, '2026-10-05T09:30:00', 1, 1, 2), (102, '2026-11-12T14:00:00', 1, 2, 3), (103, '2026-11-12T16:45:00', 2, 1, NULL), (104, '2026-12-01T08:15:00', 3, 3, 1);
INSERT dbo.OrderLines VALUES (101, 1, 1, 2, 1700.00), (101, 2, 2, 8, 2564.00), (102, 1, 3, 3, 2970.00), (103, 1, 4, 10, 1499.00), (103, 2, 3, 1, 990.00), (104, 1, 2, 4, 1282.00);
INSERT dbo.Payments VALUES (1, 101, 2000.00, '2026-10-06'), (2, 101, 2264.00, '2026-11-01'), (3, 103, 2489.00, '2026-11-20');
INSERT dbo.MonthlyTargets VALUES (202610, 1, 20260915, 4000.00), (202611, 1, 20261020, 5000.00), (202611, 2, 20261031, 3000.00), (202612, 1, 20261130, 6000.00), (202612, 2, 20261201, 3500.00);
INSERT dbo.CityRegions VALUES (N'חיפה', N'צפון'), (N'תל אביב', N'מרכז'), (N'באר שבע', N'דרום');
GO
-- אילו עובדים כל משתמש רואה, להדגמה של הרשאות רוחב. בלי מפתח זר, כמו טבלה שמגיעה ממערכת אחרת.
CREATE TABLE dbo.UserEmployees (UserName nvarchar(60) NOT NULL, EmployeeId int NOT NULL, PRIMARY KEY (UserName, EmployeeId));
INSERT dbo.UserEmployees VALUES (N'דנה', 1), (N'יוסי', 2), (N'יוסי', 3);
GO
EXEC sys.sp_addextendedproperty N'MS_Description', N'עיר מגורים', N'SCHEMA', N'dbo', N'TABLE', N'Customers', N'COLUMN', N'City';
GO
CREATE PROCEDURE dbo.SalesByCustomer @FromDate date, @MinTotal decimal(12, 2) = NULL, @RowsFound int = 0 OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SELECT c.Name AS CustomerName, c.City, o.OrderId, o.OrderDate, SUM(l.LineTotal) AS Total
    FROM dbo.Customers AS c
    JOIN dbo.Orders AS o ON o.CustomerId = c.CustomerId
    JOIN dbo.OrderLines AS l ON l.OrderId = o.OrderId
    WHERE o.OrderDate >= @FromDate
    GROUP BY c.Name, c.City, o.OrderId, o.OrderDate
    HAVING @MinTotal IS NULL OR SUM(l.LineTotal) >= @MinTotal
    ORDER BY Total DESC;
    SET @RowsFound = @@ROWCOUNT;
END
GO
-- פרוצדורה שמשנה נתונים. היא כאן כדי להראות שהמחולל חוסם אותה.
CREATE PROCEDURE dbo.MoveOrdersToToday @CustomerId int
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.Orders SET OrderDate = SYSDATETIME() WHERE CustomerId = @CustomerId;
    SELECT OrderId, OrderDate FROM dbo.Orders WHERE CustomerId = @CustomerId;
END
GO
