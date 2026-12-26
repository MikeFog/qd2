CREATE PROCEDURE [dbo].[RollerByFilePath]
(
@path nvarchar(1024)
)
AS
SET NOCOUNT ON

-- У какого ролика записан файл (веб, загрузка файла в карточке ролика). Вся таблица, без отбора: копии роликов
-- «для всех фирм» (parentID), которых не отдаёт Rollers, неактивные и пустышки — тоже владельцы файла.
SELECT TOP (1)
	r.rollerID,
	r.name,
	f.name as firmName
FROM
	[Roller] r
	LEFT JOIN Firm f ON f.firmID = r.firmID
WHERE
	r.[path] = @path
ORDER BY
	CASE WHEN r.parentID IS NULL THEN 0 ELSE 1 END,
	r.rollerID DESC
GO
GRANT EXECUTE
    ON OBJECT::[dbo].[RollerByFilePath] TO PUBLIC
    AS [dbo];
