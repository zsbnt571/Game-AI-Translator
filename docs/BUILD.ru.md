# Fusion 1.3.0 · Build

Используйте Windows x64, PowerShell 7, Python 3.11 или новее и .NET SDK 10.0.103 из global.json. Запустите команду в свежей копии исходников. Для восстановления пакетов CUE4Parse, Microsoft.Bcl.Memory и сред .NET нужен доступ к NuGet, если пакеты отсутствуют в кэше. Результаты находятся в Build/Publish и Build/Helpers. Используются готовые компоненты. Скрипт не собирает среду OCR и все зависимости с нуля. Закрытые библиотеки игр и движков не входят в архив.

~~~powershell
pwsh -NoProfile -File ./tools/Build-Desktop.ps1
~~~
