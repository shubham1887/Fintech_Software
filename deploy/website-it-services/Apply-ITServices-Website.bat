@echo off
REM Puts the IT-services content on the public website (Home, Services, About, Contact)
REM of the live finocore_db. The old pages are copied to dbo.WebsitePageBackup_20261118 first.
REM The site shows the new text within about 2 minutes (public page cache).
cd /d "%~dp0"
sqlcmd -S "localhost\SQLEXPRESS" -E -C -I -b -d finocore_db -i "Apply-ITServices-Website.sql"
if errorlevel 1 (
  echo.
  echo FAILED - nothing was changed.
) else (
  echo.
  echo Done. Open the website after 2 minutes.
)
pause
