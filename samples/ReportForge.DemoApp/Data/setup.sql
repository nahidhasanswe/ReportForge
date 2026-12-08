-- Sample database for the stored procedure demo. Creates only the ReportForgeDemo database and one procedure.
IF DB_ID('ReportForgeDemo') IS NULL CREATE DATABASE ReportForgeDemo;
GO
USE ReportForgeDemo;
GO
CREATE OR ALTER PROCEDURE dbo.usp_RegionSales @Year int AS
BEGIN
    SET NOCOUNT ON;
    SELECT N'Sales by region' AS Title, @Year AS [Year];

    SELECT v.Region, v.Orders, v.Total
    FROM (VALUES (2025, N'Dhaka', 96, CAST(31877.25 AS decimal(12, 2))),
                 (2025, N'Sylhet', 34, CAST(9040.00 AS decimal(12, 2))),
                 (2026, N'Dhaka', 141, CAST(50992.75 AS decimal(12, 2))),
                 (2026, N'Chattogram', 83, CAST(30415.00 AS decimal(12, 2))),
                 (2026, N'Sylhet', 52, CAST(14980.50 AS decimal(12, 2)))) v([Year], Region, Orders, Total)
    WHERE v.[Year] = @Year
    ORDER BY v.Total DESC;
END
GO
