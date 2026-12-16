@echo off
rem Przywraca Eksplorator Windows jako domyslny (usuwa przejecie folderow i Win+E przez Explorer3000).
rem Dziala niezaleznie od samej aplikacji, takze gdy Explorer3000 sie nie uruchamia.

for %%K in (Directory Drive) do (
  reg query "HKCU\Software\Classes\%%K\shell" /ve 2>nul | find /i "explorer3000" >nul && reg delete "HKCU\Software\Classes\%%K\shell" /ve /f >nul 2>&1
  reg delete "HKCU\Software\Classes\%%K\shell\explorer3000" /f >nul 2>&1
)
reg delete "HKCU\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}" /f >nul 2>&1

if /i not "%~1"=="/quiet" (
  echo.
  echo Przywrocono Eksplorator Windows jako domyslny eksplorator plikow.
  echo Windows File Explorer is the default file explorer again.
  echo.
  pause
)
