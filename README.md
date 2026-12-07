# CD-Brenner

Einfaches Windows-Programm zum Brennen von MP3-Dateien auf CD.

- **Audio-CD**: läuft in jedem CD-Player und Autoradio (max. 80 Min., 99 Titel). Die MP3s werden beim Brennen umgewandelt.
- **MP3-CD**: die Dateien werden direkt auf die CD kopiert (ca. 700 MB, viele Stunden Musik). Braucht einen MP3-fähigen Player.

## Bedienung

1. MP3-Dateien oder ganze Ordner ins Fenster ziehen (oder „MP3s hinzufügen“).
2. Reihenfolge per Ziehen mit der Maus oder mit ▲/▼ (Alt+↑/↓) ändern.
3. Titel, Interpret, Album, Jahr und Genre per Doppelklick bearbeiten. Mehrere Titel auf einmal: Titel auswählen, oben die Felder ausfüllen, „Übernehmen“.
4. CD-Art wählen, leere CD einlegen, „CD brennen“.

Zusammenstellungen lassen sich als `.cdbproj` speichern und wieder öffnen (Strg+S / Strg+O).
Die Original-MP3s werden **nie verändert** – Namen und Tags werden nur in Kopien auf der CD geschrieben.

### Einstellungen

| Einstellung | Bedeutung |
|---|---|
| Brenner | Laufwerk (↻ bzw. F5 prüft neu) |
| Geschwindigkeit | „Maximal“ oder eine feste Geschwindigkeit; langsamer hilft bei älteren Playern |
| Danach auswerfen | CD nach dem Brennen auswerfen |
| CD-Name | Name der CD im Explorer (MP3-CD, max. 15 Zeichen) |
| CD-RW löschen | Wiederbeschreibbare CD leeren |

Die CD wird immer abgeschlossen, damit sie in normalen Playern läuft.

### Einschränkungen

- **Kein CD-Text auf Audio-CDs**: Der verwendete Track-at-Once-Modus der Windows-Brennschnittstelle (IMAPI2) kann ihn nicht schreiben. Titelnamen erscheinen deshalb nur bei MP3-CDs im Display. (Möglich wäre CD-Text nur über den Raw-/Disc-at-Once-Modus mit selbst erzeugten Subkanal-Daten.)
- Zwischen den Titeln einer Audio-CD liegen immer 2 Sekunden Pause (Track-at-Once).

## Bauen

Benötigt das .NET 10 SDK.

```powershell
dotnet build
```

Test der Brenn-Engine (ohne Laufwerk: Umwandlung, ISO-Abbild, Tags):

```powershell
dotnet run --project tests/CdBrenner.SmokeTest
```

Eigenständige EXE (läuft ohne installiertes .NET):

```powershell
dotnet publish src/CdBrenner -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

## Aufbau

- `src/CdBrenner.Core` – Brenn-Engine: IMAPI2 (Windows-Brennschnittstelle), MP3→CD-Audio (NAudio), Tags (TagLib#)
- `src/CdBrenner` – WPF-Oberfläche
- `tests/CdBrenner.SmokeTest` – Selbsttest ohne Brenner
