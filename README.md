# Cursor-Wechsler

Kleines Windows-Programm, mit dem du Mauszeiger-Sets ansiehst, testest und mit einem Klick einstellst. Es nutzt nur die normalen Windows-Einstellungen: kein Autostart, kein Hintergrundprozess, keine Installation.

![Fenster mit drei Beispiel-Sets](docs/screenshot.png)

## Funktionen

- **Live-Vorschau:** Über einer Karte wird der Mauszeiger zum jeweiligen Cursor, auf dem Knopf zur Hover-Version.
- **Anwenden:** Setzt "Normale Auswahl" und "Linkauswahl". Danach kann das Programm geschlossen werden.
- **Größe:** 32, 48, 64, 96 oder 128 px.
- **Import:** Roblox-Cursor-Packs als ZIP oder PNG werden automatisch in `.cur` umgewandelt, auch per Drag and Drop.
- **Zurücksetzen:** Stellt alle Zeiger und die Größe auf den Windows-Standard.

## Start

1. `Cursor-Wechsler.zip` unter **Releases** herunterladen und komplett entpacken.
2. `CursorWechsler.exe` starten.

Voraussetzung ist Windows 10 oder 11. Die EXE ist nicht signiert, deshalb kann beim ersten Start eine SmartScreen-Warnung erscheinen.

## Eigene Cursor

**Importieren:** Das Pack muss diese beiden Dateien enthalten. Der Klickpunkt ist die Bildmitte.

| Datei | Verwendung |
| --- | --- |
| `ArrowFarCursor.png` | normaler Zeiger |
| `ArrowCursor.png` | Zeiger über Links und Buttons |

**Fertige Cursor:** Lege in `assets` einen Ordner mit dem Namen des Sets an, darin `normal.cur` und `hover.cur` (oder `.ani`).

Importierte Sets stehen in der `.gitignore`. Viele Packs dürfen nur privat genutzt werden, prüfe vor dem Weitergeben die Lizenz.

## Kommandozeile

```bat
CursorWechsler.exe --apply "Pfeil Blau" 64
CursorWechsler.exe --import pack.zip
CursorWechsler.exe --reset
```

## Selbst bauen

`build.cmd` ausführen. Das Skript nutzt den in Windows enthaltenen C#-Compiler, ein SDK ist nicht nötig.

Bei jedem Push auf `main` baut GitHub Actions das Programm. Klappt der Build, entsteht automatisch ein Release mit `Cursor-Wechsler.zip`. Die letzte Stelle der Version zählt dabei hoch (`v1.0.0`, `v1.0.1`, ...).

Für einen größeren Versionssprung selbst ein Tag setzen, danach wird von dort weitergezählt:

```bat
git tag v1.1.0
git push origin v1.1.0
```

## Was geändert wird

| Ort | Inhalt |
| --- | --- |
| `HKCU\Control Panel\Cursors` | Zeiger, Schema und Größe |
| `HKCU\Software\Microsoft\Accessibility` | Stellung des Größenreglers |
| `%LOCALAPPDATA%\Cursor-Wechsler` | Kopie der angewendeten Sets |

Für die Größe nutzt das Programm den undokumentierten Aufruf `SystemParametersInfo(0x2029)`. Lehnt Windows ihn ab, gilt die Größe nach dem nächsten Anmelden.

## Grenzen

- Der Hover-Cursor erscheint nur dort, wo ein Programm die Hand anzeigt. Viele normale Windows-Buttons behalten den Pfeil.
- Spiele mit eigenem Cursor übernehmen ihn nicht.
- Der Größenregler in den Windows-Einstellungen kann eigene Cursor wieder ersetzen. Dann das Set einfach neu anwenden.

## Lizenz

[MIT](LICENSE), gilt auch für die drei Beispiel-Cursor in `assets`.
