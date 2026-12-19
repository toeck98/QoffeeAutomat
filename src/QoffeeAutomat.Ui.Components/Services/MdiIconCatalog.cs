using MudBlazor;

namespace QoffeeAutomat.Ui.Components.Services;

/// <summary>One icon of the <see cref="MdiIconCatalog"/>.</summary>
/// <param name="MdiName">The Home Assistant name, for example <c>mdi:play</c>.</param>
/// <param name="Category">The category id, one of <see cref="MdiIconCatalog.Categories"/>.</param>
/// <param name="PreviewIcon">The bundled Material icon (an SVG path) that stands for the icon in the UI.</param>
/// <param name="Keywords">Lower-case search words in English and German.</param>
public sealed record MdiIconEntry(string MdiName, string Category, string PreviewIcon, string Keywords);

/// <summary>
/// A curated, categorized catalog of common Material Design Icons for the icon picker. It is bundled with the UI and needs
/// no network (D-015): Home Assistant draws the real <c>mdi:</c> icon, the UI shows a similar bundled preview.
/// </summary>
public static class MdiIconCatalog
{
    /// <summary>The icon of the fallback preview, for a name that is not in the catalog.</summary>
    public const string FallbackPreview = Icons.Material.Filled.Apps;

    /// <summary>The category ids in display order.</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        "Apps", "Media", "Audio", "Gaming", "System", "Power", "Network", "Light", "Files", "Actions",
    ];

    private static readonly MdiIconEntry[] Entries =
    [
        // Apps
        E("mdi:application", "Apps", Icons.Material.Filled.Apps, "app anwendung programm application software"),
        E("mdi:apps", "Apps", Icons.Material.Filled.Apps, "apps anwendungen programme grid raster"),
        E("mdi:web", "Apps", Icons.Material.Filled.Language, "browser web internet webseite website"),
        E("mdi:google-chrome", "Apps", Icons.Material.Filled.Language, "chrome google browser web internet"),
        E("mdi:firefox", "Apps", Icons.Material.Filled.Language, "firefox mozilla browser web internet"),
        E("mdi:microsoft-edge", "Apps", Icons.Material.Filled.Language, "edge microsoft browser web internet"),
        E("mdi:email", "Apps", Icons.Material.Filled.Mail, "mail email e-mail post nachricht brief outlook thunderbird"),
        E("mdi:microsoft-outlook", "Apps", Icons.Material.Filled.Mail, "outlook microsoft mail email post kalender"),
        E("mdi:chat", "Apps", Icons.Material.Filled.Chat, "chat nachricht messenger unterhaltung gespraech"),
        E("mdi:slack", "Apps", Icons.Material.Filled.Forum, "slack chat team nachricht arbeit work"),
        E("mdi:microsoft-teams", "Apps", Icons.Material.Filled.Forum, "teams microsoft chat besprechung meeting arbeit work"),
        E("mdi:telegram", "Apps", Icons.Material.Filled.Chat, "telegram chat messenger nachricht"),
        E("mdi:whatsapp", "Apps", Icons.Material.Filled.Chat, "whatsapp chat messenger nachricht"),
        E("mdi:discord", "Apps", Icons.Material.Filled.VoiceChat, "discord chat voice sprache gaming team"),
        E("mdi:video", "Apps", Icons.Material.Filled.Videocam, "video zoom videokonferenz konferenz meeting kamera"),
        E("mdi:phone", "Apps", Icons.Material.Filled.Phone, "telefon phone anruf call"),
        E("mdi:calendar", "Apps", Icons.Material.Filled.CalendarMonth, "kalender calendar termin datum date event"),
        E("mdi:calculator", "Apps", Icons.Material.Filled.Calculate, "rechner taschenrechner calculator rechnen mathe"),
        E("mdi:note-text", "Apps", Icons.Material.Filled.EditNote, "notiz notizen notepad editor text note"),
        E("mdi:console", "Apps", Icons.Material.Filled.Terminal, "terminal konsole console shell powershell cmd befehl"),
        E("mdi:console-line", "Apps", Icons.Material.Filled.Terminal, "terminal konsole console eingabe prompt"),
        E("mdi:microsoft-visual-studio-code", "Apps", Icons.Material.Filled.Code, "vscode visual studio code editor entwicklung programmieren"),
        E("mdi:code-braces", "Apps", Icons.Material.Filled.DataObject, "code programmieren entwicklung developer klammern"),
        E("mdi:microsoft-word", "Apps", Icons.Material.Filled.Article, "word microsoft office dokument text"),
        E("mdi:microsoft-excel", "Apps", Icons.Material.Filled.Article, "excel microsoft office tabelle spreadsheet"),
        E("mdi:microsoft-powerpoint", "Apps", Icons.Material.Filled.Slideshow, "powerpoint microsoft office praesentation presentation folien"),
        E("mdi:palette", "Apps", Icons.Material.Filled.Palette, "farbe malen paint zeichnen grafik design gimp"),
        E("mdi:brush", "Apps", Icons.Material.Filled.Brush, "pinsel brush malen kunst bildbearbeitung photoshop"),
        E("mdi:cube-outline", "Apps", Icons.Material.Filled.ViewInAr, "3d wuerfel cube blender modell modeling"),
        E("mdi:shopping", "Apps", Icons.Material.Filled.Storefront, "shop einkaufen laden store einkauf"),
        E("mdi:book-open-variant", "Apps", Icons.Material.Filled.MenuBook, "buch lesen book reader ebook"),
        E("mdi:newspaper", "Apps", Icons.Material.Filled.Newspaper, "zeitung news nachrichten newspaper"),

        // Media
        E("mdi:play", "Media", Icons.Material.Filled.PlayArrow, "abspielen wiedergabe start play los"),
        E("mdi:pause", "Media", Icons.Material.Filled.Pause, "pause anhalten pausieren"),
        E("mdi:stop", "Media", Icons.Material.Filled.Stop, "stopp stop beenden anhalten"),
        E("mdi:skip-next", "Media", Icons.Material.Filled.SkipNext, "naechster weiter vor skip next titel"),
        E("mdi:skip-previous", "Media", Icons.Material.Filled.SkipPrevious, "vorheriger zurueck skip previous titel"),
        E("mdi:shuffle", "Media", Icons.Material.Filled.Shuffle, "zufall zufaellig shuffle mischen"),
        E("mdi:repeat", "Media", Icons.Material.Filled.Replay, "wiederholen repeat loop schleife"),
        E("mdi:playlist-play", "Media", Icons.Material.Filled.PlaylistPlay, "playlist wiedergabeliste liste musik"),
        E("mdi:movie", "Media", Icons.Material.Filled.Movie, "film movie kino video"),
        E("mdi:video-outline", "Media", Icons.Material.Filled.Videocam, "video kamera camera film"),
        E("mdi:television", "Media", Icons.Material.Filled.Tv, "fernseher tv television bildschirm"),
        E("mdi:television-play", "Media", Icons.Material.Filled.LiveTv, "fernsehen tv stream live serie"),
        E("mdi:youtube", "Media", Icons.Material.Filled.Slideshow, "youtube video stream"),
        E("mdi:netflix", "Media", Icons.Material.Filled.LiveTv, "netflix serie film stream"),
        E("mdi:twitch", "Media", Icons.Material.Filled.LiveTv, "twitch stream live gaming"),
        E("mdi:plex", "Media", Icons.Material.Filled.VideoLibrary, "plex mediathek media server film serie"),
        E("mdi:vlc", "Media", Icons.Material.Filled.PlayArrow, "vlc player video abspielen mediaplayer"),
        E("mdi:record-rec", "Media", Icons.Material.Filled.FiberManualRecord, "aufnahme aufnehmen record rec obs streamen"),
        E("mdi:camera", "Media", Icons.Material.Filled.PhotoCamera, "kamera foto camera photo bild"),
        E("mdi:image", "Media", Icons.Material.Filled.Image, "bild foto image picture galerie"),
        E("mdi:cast", "Media", Icons.Material.Filled.Cast, "cast streamen uebertragen chromecast"),
        E("mdi:monitor-screenshot", "Media", Icons.Material.Filled.Screenshot, "screenshot bildschirmfoto bildschirm aufnahme"),
        E("mdi:subtitles", "Media", Icons.Material.Filled.Subtitles, "untertitel subtitles text"),
        E("mdi:podcast", "Media", Icons.Material.Filled.Podcasts, "podcast radio sendung"),
        E("mdi:library-music", "Media", Icons.Material.Filled.LibraryMusic, "musikbibliothek bibliothek library musik"),

        // Audio
        E("mdi:volume-high", "Audio", Icons.Material.Filled.VolumeUp, "lautstaerke lautstärke laut volume ton sound audio musik music"),
        E("mdi:volume-medium", "Audio", Icons.Material.Filled.VolumeDown, "lautstaerke lautstärke mittel volume ton sound"),
        E("mdi:volume-low", "Audio", Icons.Material.Filled.VolumeDown, "lautstaerke lautstärke leise volume ton sound"),
        E("mdi:volume-off", "Audio", Icons.Material.Filled.VolumeOff, "stumm mute lautlos ton aus volume"),
        E("mdi:volume-mute", "Audio", Icons.Material.Filled.VolumeOff, "stumm mute lautlos stummschalten"),
        E("mdi:music", "Audio", Icons.Material.Filled.MusicNote, "musik music lied song titel audio"),
        E("mdi:music-note", "Audio", Icons.Material.Filled.MusicNote, "musik music note lied song"),
        E("mdi:spotify", "Audio", Icons.Material.Filled.Audiotrack, "spotify musik music streaming playlist"),
        E("mdi:headphones", "Audio", Icons.Material.Filled.Headphones, "kopfhoerer headphones audio musik"),
        E("mdi:headset", "Audio", Icons.Material.Filled.HeadsetMic, "headset kopfhoerer mikrofon sprechen"),
        E("mdi:microphone", "Audio", Icons.Material.Filled.Mic, "mikrofon microphone aufnahme sprache voice"),
        E("mdi:microphone-off", "Audio", Icons.Material.Filled.MicOff, "mikrofon aus mute stumm microphone off"),
        E("mdi:speaker", "Audio", Icons.Material.Filled.SpeakerGroup, "lautsprecher speaker box boxen audio"),
        E("mdi:surround-sound", "Audio", Icons.Material.Filled.SurroundSound, "surround heimkino soundanlage audio receiver"),
        E("mdi:equalizer", "Audio", Icons.Material.Filled.Equalizer, "equalizer klang sound pegel audio"),
        E("mdi:piano", "Audio", Icons.Material.Filled.Piano, "klavier piano musik instrument"),
        E("mdi:radio", "Audio", Icons.Material.Filled.Podcasts, "radio sender fm webradio"),
        E("mdi:account-voice", "Audio", Icons.Material.Filled.RecordVoiceOver, "stimme sprache voice sprechen ansage"),

        // Gaming
        E("mdi:gamepad-variant", "Gaming", Icons.Material.Filled.Gamepad, "spiel game gaming gamepad controller zocken"),
        E("mdi:controller", "Gaming", Icons.Material.Filled.SportsEsports, "controller konsole spiel game gaming zocken"),
        E("mdi:steam", "Gaming", Icons.Material.Filled.SportsEsports, "steam spiel game gaming valve zocken"),
        E("mdi:minecraft", "Gaming", Icons.Material.Filled.Games, "minecraft spiel game bloecke gaming"),
        E("mdi:dice-multiple", "Gaming", Icons.Material.Filled.Casino, "wuerfel dice brettspiel spiel zufall"),
        E("mdi:joystick", "Gaming", Icons.Material.Filled.VideogameAsset, "joystick arcade spiel game retro"),
        E("mdi:puzzle", "Gaming", Icons.Material.Filled.Toys, "puzzle raetsel spiel game"),
        E("mdi:soccer", "Gaming", Icons.Material.Filled.SportsSoccer, "fussball soccer sport spiel"),
        E("mdi:trophy", "Gaming", Icons.Material.Filled.Star, "pokal trophaee trophy erfolg achievement sieg"),
        E("mdi:robot", "Gaming", Icons.Material.Filled.SmartToy, "roboter robot bot ki spielzeug"),
        E("mdi:car", "Gaming", Icons.Material.Filled.DirectionsCar, "auto car rennspiel racing fahren"),
        E("mdi:airplane", "Gaming", Icons.Material.Filled.Flight, "flugzeug airplane flug simulator fliegen"),

        // System
        E("mdi:monitor", "System", Icons.Material.Filled.DesktopWindows, "monitor bildschirm display screen pc computer"),
        E("mdi:desktop-tower", "System", Icons.Material.Filled.Computer, "pc computer rechner tower desktop"),
        E("mdi:laptop", "System", Icons.Material.Filled.Laptop, "laptop notebook computer rechner"),
        E("mdi:cellphone", "System", Icons.Material.Filled.Smartphone, "handy smartphone telefon cellphone mobil"),
        E("mdi:tablet", "System", Icons.Material.Filled.Tablet, "tablet ipad pad"),
        E("mdi:watch", "System", Icons.Material.Filled.Watch, "uhr smartwatch watch"),
        E("mdi:cog", "System", Icons.Material.Filled.Settings, "einstellungen settings konfiguration zahnrad optionen system"),
        E("mdi:tune", "System", Icons.Material.Filled.Tune, "regler tune anpassen einstellung mixer"),
        E("mdi:wrench", "System", Icons.Material.Filled.Build, "werkzeug schluessel wartung tool repair reparatur"),
        E("mdi:memory", "System", Icons.Material.Filled.Memory, "arbeitsspeicher ram memory cpu prozessor"),
        E("mdi:chip", "System", Icons.Material.Filled.Memory, "chip cpu prozessor gpu hardware"),
        E("mdi:harddisk", "System", Icons.Material.Filled.Storage, "festplatte harddisk speicher laufwerk storage ssd"),
        E("mdi:sd", "System", Icons.Material.Filled.SdCard, "sd karte speicherkarte card"),
        E("mdi:usb", "System", Icons.Material.Filled.Usb, "usb stick anschluss port"),
        E("mdi:keyboard", "System", Icons.Material.Filled.Keyboard, "tastatur keyboard eingabe tasten"),
        E("mdi:mouse", "System", Icons.Material.Filled.Mouse, "maus mouse eingabe"),
        E("mdi:printer", "System", Icons.Material.Filled.Print, "drucker printer drucken print"),
        E("mdi:speedometer", "System", Icons.Material.Filled.Speed, "tacho leistung performance speed auslastung"),
        E("mdi:chart-line", "System", Icons.Material.Filled.ShowChart, "diagramm chart verlauf statistik graph"),
        E("mdi:chart-box", "System", Icons.Material.Filled.Analytics, "analyse analytics statistik auswertung diagramm"),
        E("mdi:thermometer", "System", Icons.Material.Filled.DeviceThermostat, "temperatur thermometer waerme hitze"),
        E("mdi:fan", "System", Icons.Material.Filled.Air, "luefter fan kuehlung luft"),
        E("mdi:lock", "System", Icons.Material.Filled.Lock, "sperren sperre lock bildschirmsperre sicher"),
        E("mdi:lock-open", "System", Icons.Material.Filled.LockOpen, "entsperren offen unlock aufschliessen"),
        E("mdi:shield-check", "System", Icons.Material.Filled.Shield, "schutz sicherheit shield antivirus sicher"),
        E("mdi:key", "System", Icons.Material.Filled.VpnKey, "schluessel key passwort password zugang"),
        E("mdi:fingerprint", "System", Icons.Material.Filled.Fingerprint, "fingerabdruck fingerprint login biometrie"),
        E("mdi:account", "System", Icons.Material.Filled.AccountCircle, "benutzer user konto account person profil"),
        E("mdi:account-group", "System", Icons.Material.Filled.Group, "benutzer gruppe group team personen"),
        E("mdi:bug", "System", Icons.Material.Filled.BugReport, "fehler bug debug testen"),
        E("mdi:bell", "System", Icons.Material.Filled.Notifications, "benachrichtigung bell notification klingel meldung alarm"),
        E("mdi:clock-outline", "System", Icons.Material.Filled.Schedule, "uhr zeit clock time zeitplan schedule"),
        E("mdi:timer-outline", "System", Icons.Material.Filled.Timer, "timer stoppuhr countdown zeit"),
        E("mdi:alarm", "System", Icons.Material.Filled.AlarmOn, "wecker alarm weckruf"),
        E("mdi:history", "System", Icons.Material.Filled.History, "verlauf history protokoll log chronik"),
        E("mdi:home", "System", Icons.Material.Filled.Home, "zuhause home haus startseite"),
        E("mdi:eye-off", "System", Icons.Material.Filled.VisibilityOff, "verbergen unsichtbar ausblenden hide privat"),
        E("mdi:star", "System", Icons.Material.Filled.Star, "stern favorit star favorite wichtig"),
        E("mdi:heart", "System", Icons.Material.Filled.Favorite, "herz favorit heart liebe mag"),
        E("mdi:bed", "System", Icons.Material.Filled.Bedtime, "schlafen bett sleep nacht ruhe"),
        E("mdi:coffee", "System", Icons.Material.Filled.Coffee, "kaffee coffee pause qoffee getraenk"),

        // Power
        E("mdi:power", "Power", Icons.Material.Filled.PowerSettingsNew, "ausschalten einschalten herunterfahren shutdown power strom ein aus"),
        E("mdi:power-off", "Power", Icons.Material.Filled.PowerOff, "ausschalten aus off power strom ausgeschaltet"),
        E("mdi:power-plug", "Power", Icons.Material.Filled.PowerInput, "stecker steckdose plug strom netzteil"),
        E("mdi:restart", "Power", Icons.Material.Filled.RestartAlt, "neustart neu starten restart reboot"),
        E("mdi:power-sleep", "Power", Icons.Material.Filled.Bedtime, "standby ruhezustand schlafen sleep suspend energiesparen"),
        E("mdi:sleep", "Power", Icons.Material.Filled.NightsStay, "schlafen ruhezustand sleep hibernate nacht"),
        E("mdi:logout", "Power", Icons.Material.Filled.Logout, "abmelden logout ausloggen sitzung beenden"),
        E("mdi:login", "Power", Icons.Material.Filled.Login, "anmelden login einloggen sitzung"),
        E("mdi:flash", "Power", Icons.Material.Filled.FlashOn, "blitz flash strom energie schnell"),
        E("mdi:lightning-bolt", "Power", Icons.Material.Filled.ElectricBolt, "blitz strom energie electric spannung"),
        E("mdi:battery", "Power", Icons.Material.Filled.BatteryFull, "akku batterie battery ladestand"),
        E("mdi:battery-charging", "Power", Icons.Material.Filled.BatteryChargingFull, "akku laden battery charging ladekabel"),
        E("mdi:flash-outline", "Power", Icons.Material.Filled.ElectricalServices, "strom verbrauch energie power electricity"),

        // Network
        E("mdi:wifi", "Network", Icons.Material.Filled.Wifi, "wlan wifi funk netzwerk internet"),
        E("mdi:lan", "Network", Icons.Material.Filled.Lan, "netzwerk lan ethernet kabel network"),
        E("mdi:router-wireless", "Network", Icons.Material.Filled.Router, "router fritzbox modem netzwerk wlan"),
        E("mdi:ethernet-cable", "Network", Icons.Material.Filled.Cable, "ethernet kabel netzwerk lan cable"),
        E("mdi:network", "Network", Icons.Material.Filled.SettingsEthernet, "netzwerk network verbindung ethernet"),
        E("mdi:server", "Network", Icons.Material.Filled.Dns, "server dns nas rechenzentrum host"),
        E("mdi:cloud", "Network", Icons.Material.Filled.Cloud, "wolke cloud online speicher"),
        E("mdi:cloud-sync", "Network", Icons.Material.Filled.CloudSync, "cloud sync synchronisieren abgleich"),
        E("mdi:backup-restore", "Network", Icons.Material.Filled.Backup, "backup sicherung wiederherstellen restore"),
        E("mdi:earth", "Network", Icons.Material.Filled.Public, "welt erde internet global earth world"),
        E("mdi:bluetooth", "Network", Icons.Material.Filled.Bluetooth, "bluetooth funk verbinden kopplung"),
        E("mdi:check-network", "Network", Icons.Material.Filled.NetworkCheck, "netzwerktest ping verbindung pruefen network check"),
        E("mdi:sync", "Network", Icons.Material.Filled.SyncAlt, "synchronisieren sync abgleich austausch"),
        E("mdi:cast-connected", "Network", Icons.Material.Filled.Cast, "verbunden cast uebertragung streaming"),
        E("mdi:email-send", "Network", Icons.Material.Filled.Email, "senden versenden send mail nachricht"),
        E("mdi:qrcode", "Network", Icons.Material.Filled.QrCode, "qr code scannen koppeln"),

        // Light
        E("mdi:lightbulb", "Light", Icons.Material.Filled.Lightbulb, "licht lampe gluehbirne light lamp beleuchtung"),
        E("mdi:lightbulb-on", "Light", Icons.Material.Filled.LightbulbCircle, "licht an lampe ein light on beleuchtung"),
        E("mdi:lightbulb-outline", "Light", Icons.Material.Filled.WbIncandescent, "licht lampe aus gluehbirne light off"),
        E("mdi:lamp", "Light", Icons.Material.Filled.Highlight, "lampe stehlampe leuchte lamp"),
        E("mdi:weather-sunny", "Light", Icons.Material.Filled.WbSunny, "sonne sonnig tag hell sun day"),
        E("mdi:white-balance-sunny", "Light", Icons.Material.Filled.LightMode, "hell tag helligkeit sonne light mode"),
        E("mdi:brightness-6", "Light", Icons.Material.Filled.Brightness6, "helligkeit brightness dimmen kontrast"),
        E("mdi:brightness-4", "Light", Icons.Material.Filled.Brightness4, "dunkel dimmen helligkeit dark brightness"),
        E("mdi:brightness-7", "Light", Icons.Material.Filled.Brightness7, "hell maximal helligkeit brightness"),
        E("mdi:weather-night", "Light", Icons.Material.Filled.NightsStay, "nacht mond abend dunkel night moon"),
        E("mdi:moon-waning-crescent", "Light", Icons.Material.Filled.NightlightRound, "mond nachtlicht nacht moon nightlight"),
        E("mdi:theme-light-dark", "Light", Icons.Material.Filled.Nightlight, "dunkelmodus darkmode hell dunkel theme"),
        E("mdi:blinds", "Light", Icons.Material.Filled.Blinds, "rollo jalousie blinds rollladen"),
        E("mdi:curtains-closed", "Light", Icons.Material.Filled.CurtainsClosed, "vorhang gardine curtains"),
        E("mdi:door", "Light", Icons.Material.Filled.DoorFront, "tuer door eingang"),
        E("mdi:doorbell", "Light", Icons.Material.Filled.Doorbell, "klingel tuerklingel doorbell"),
        E("mdi:garage", "Light", Icons.Material.Filled.Garage, "garage tor garagentor"),
        E("mdi:sofa", "Light", Icons.Material.Filled.Weekend, "sofa wohnzimmer couch living room"),
        E("mdi:water", "Light", Icons.Material.Filled.WaterDrop, "wasser water tropfen"),
        E("mdi:snowflake", "Light", Icons.Material.Filled.AcUnit, "schnee kalt kuehlen snowflake klima"),
        E("mdi:fire", "Light", Icons.Material.Filled.Whatshot, "feuer heiss heizen fire hot heizung"),

        // Files
        E("mdi:folder", "Files", Icons.Material.Filled.Folder, "ordner folder verzeichnis dateien explorer"),
        E("mdi:folder-open", "Files", Icons.Material.Filled.FolderOpen, "ordner oeffnen folder open explorer"),
        E("mdi:folder-zip", "Files", Icons.Material.Filled.FolderZip, "zip archiv komprimiert entpacken archive"),
        E("mdi:folder-plus", "Files", Icons.Material.Filled.CreateNewFolder, "neuer ordner folder new anlegen"),
        E("mdi:folder-account", "Files", Icons.Material.Filled.FolderShared, "freigabe geteilt shared ordner netzlaufwerk"),
        E("mdi:file", "Files", Icons.Material.Filled.InsertDriveFile, "datei file dokument"),
        E("mdi:file-document", "Files", Icons.Material.Filled.Article, "dokument document text datei"),
        E("mdi:file-download", "Files", Icons.Material.Filled.FileDownload, "herunterladen download datei laden"),
        E("mdi:content-copy", "Files", Icons.Material.Filled.ContentCopy, "kopieren copy duplizieren"),
        E("mdi:content-paste", "Files", Icons.Material.Filled.ContentPaste, "einfuegen paste zwischenablage clipboard"),
        E("mdi:text-box", "Files", Icons.Material.Filled.TextSnippet, "text snippet textdatei notiz"),
        E("mdi:clipboard-list", "Files", Icons.Material.Filled.Checklist, "liste checkliste aufgaben todo clipboard"),
        E("mdi:note-edit", "Files", Icons.Material.Filled.StickyNote2, "notiz bearbeiten haftnotiz memo note"),
        E("mdi:magnify", "Files", Icons.Material.Filled.ManageSearch, "suchen suche find search lupe"),
        E("mdi:filter", "Files", Icons.Material.Filled.FilterAlt, "filter sortieren eingrenzen"),
        E("mdi:delete-forever", "Files", Icons.Material.Filled.DeleteForever, "loeschen delete muelleimer entfernen papierkorb"),
        E("mdi:image-multiple", "Files", Icons.Material.Filled.PhotoLibrary, "bilder fotos galerie pictures bibliothek"),

        // Actions
        E("mdi:play-circle", "Actions", Icons.Material.Filled.PlayCircle, "ausfuehren starten run start los action"),
        E("mdi:pause-circle", "Actions", Icons.Material.Filled.PauseCircle, "pausieren pause anhalten halt"),
        E("mdi:refresh", "Actions", Icons.Material.Filled.Refresh, "aktualisieren refresh neu laden reload"),
        E("mdi:autorenew", "Actions", Icons.Material.Filled.Autorenew, "erneuern autorenew automatisch wiederholen"),
        E("mdi:undo", "Actions", Icons.Material.Filled.Undo, "rueckgaengig undo zurueck"),
        E("mdi:reply", "Actions", Icons.Material.Filled.Reply, "antworten reply zurueck"),
        E("mdi:open-in-new", "Actions", Icons.Material.Filled.OpenInNew, "oeffnen open extern neues fenster link"),
        E("mdi:exit-to-app", "Actions", Icons.Material.Filled.ExitToApp, "beenden verlassen exit schliessen quit"),
        E("mdi:check", "Actions", Icons.Material.Filled.Check, "ok haken check bestaetigen fertig erledigt"),
        E("mdi:check-all", "Actions", Icons.Material.Filled.DoneAll, "alles erledigt fertig done all"),
        E("mdi:close", "Actions", Icons.Material.Filled.Close, "schliessen abbrechen close cancel kreuz"),
        E("mdi:cancel", "Actions", Icons.Material.Filled.Cancel, "abbrechen verbieten cancel verboten"),
        E("mdi:plus", "Actions", Icons.Material.Filled.Add, "hinzufuegen neu plus add anlegen"),
        E("mdi:pencil", "Actions", Icons.Material.Filled.Edit, "bearbeiten edit stift aendern"),
        E("mdi:content-save", "Actions", Icons.Material.Filled.Save, "speichern save sichern diskette"),
        E("mdi:link-variant", "Actions", Icons.Material.Filled.Link, "link verknuepfung verbinden url"),
        E("mdi:shuffle-variant", "Actions", Icons.Material.Filled.Shuffle, "mischen tauschen zufall shuffle swap"),
        E("mdi:magnify-plus", "Actions", Icons.Material.Filled.ZoomIn, "vergroessern zoom lupe plus"),
        E("mdi:magnify-minus", "Actions", Icons.Material.Filled.ZoomOut, "verkleinern zoom lupe minus"),
        E("mdi:script-text", "Actions", Icons.Material.Filled.Code, "skript script automatisierung automation befehl"),
        E("mdi:lightning-bolt-circle", "Actions", Icons.Material.Filled.Bolt, "aktion schnell automatik automation blitz"),
        E("mdi:eye", "Actions", Icons.Material.Filled.Visibility, "anzeigen sichtbar sehen show view auge"),
    ];

    private static readonly Dictionary<string, MdiIconEntry> ByName = BuildIndex();

    private static readonly (string Needle, bool Exact, string Icon)[] AppRules =
    [
        ("spotify", false, "mdi:spotify"),
        ("discord", false, "mdi:discord"),
        ("steam", false, "mdi:steam"),
        ("chrome", false, "mdi:google-chrome"),
        ("firefox", false, "mdi:firefox"),
        ("msedge", false, "mdi:microsoft-edge"),
        ("edge", true, "mdi:microsoft-edge"),
        ("brave", false, "mdi:web"),
        ("opera", false, "mdi:web"),
        ("vivaldi", false, "mdi:web"),
        ("obs", true, "mdi:record-rec"),
        ("obs64", true, "mdi:record-rec"),
        ("obs studio", false, "mdi:record-rec"),
        ("visual studio code", false, "mdi:microsoft-visual-studio-code"),
        ("vscode", false, "mdi:microsoft-visual-studio-code"),
        ("code", true, "mdi:microsoft-visual-studio-code"),
        ("vlc", false, "mdi:vlc"),
        ("plex", false, "mdi:plex"),
        ("kodi", false, "mdi:television-play"),
        ("netflix", false, "mdi:netflix"),
        ("twitch", false, "mdi:twitch"),
        ("youtube", false, "mdi:youtube"),
        ("slack", false, "mdi:slack"),
        ("teams", false, "mdi:microsoft-teams"),
        ("zoom", false, "mdi:video"),
        ("telegram", false, "mdi:telegram"),
        ("whatsapp", false, "mdi:whatsapp"),
        ("outlook", false, "mdi:microsoft-outlook"),
        ("thunderbird", false, "mdi:email"),
        ("winword", false, "mdi:microsoft-word"),
        ("word", true, "mdi:microsoft-word"),
        ("excel", false, "mdi:microsoft-excel"),
        ("powerpnt", false, "mdi:microsoft-powerpoint"),
        ("powerpoint", false, "mdi:microsoft-powerpoint"),
        ("notepad", false, "mdi:note-text"),
        ("powershell", false, "mdi:console"),
        ("pwsh", true, "mdi:console"),
        ("terminal", false, "mdi:console"),
        ("wt", true, "mdi:console"),
        ("cmd", true, "mdi:console"),
        ("explorer", false, "mdi:folder"),
        ("minecraft", false, "mdi:minecraft"),
        ("blender", false, "mdi:cube-outline"),
        ("calc", true, "mdi:calculator"),
        ("calculator", false, "mdi:calculator"),
        ("gimp", false, "mdi:palette"),
        ("photoshop", false, "mdi:brush"),
        ("mspaint", false, "mdi:palette"),
    ];

    /// <summary>All icons of the catalog, in category order.</summary>
    public static IReadOnlyList<MdiIconEntry> All => Entries;

    /// <summary>Finds an icon by its exact <c>mdi:</c> name.</summary>
    /// <param name="mdiName">The name, for example <c>mdi:play</c>; surrounding blanks and letter case are ignored.</param>
    /// <returns>The entry, or <c>null</c> when the name is empty or not in the catalog (it may still be a valid Home Assistant icon).</returns>
    public static MdiIconEntry? Find(string? mdiName) =>
        string.IsNullOrWhiteSpace(mdiName) ? null : ByName.GetValueOrDefault(mdiName.Trim());

    /// <summary>The bundled preview icon for a name; a neutral icon when the name is not in the catalog.</summary>
    /// <param name="mdiName">The name, for example <c>mdi:play</c>.</param>
    /// <returns>The SVG path of the preview.</returns>
    public static string PreviewOf(string? mdiName) => Find(mdiName)?.PreviewIcon ?? FallbackPreview;

    /// <summary>
    /// Searches the catalog. Every word of the query must occur in the icon name or in its English or German keywords; letter
    /// case does not matter.
    /// </summary>
    /// <param name="query">The words to look for; <c>null</c> or blank matches every icon.</param>
    /// <param name="category">The category id to restrict to; <c>null</c> or blank for all categories.</param>
    /// <returns>The matching icons in catalog order.</returns>
    public static IReadOnlyList<MdiIconEntry> Search(string? query, string? category)
    {
        string[] words = string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool anyCategory = string.IsNullOrWhiteSpace(category);

        var result = new List<MdiIconEntry>();
        foreach (MdiIconEntry entry in Entries)
        {
            if (!anyCategory && !string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (words.All(word => Matches(entry, word)))
            {
                result.Add(entry);
            }
        }

        return result;
    }

    /// <summary>Suggests an icon for a well-known application.</summary>
    /// <param name="name">The display name of the app, for example <c>Spotify</c>.</param>
    /// <param name="executable">The executable or its path, for example <c>C:\Apps\Spotify\Spotify.exe</c>.</param>
    /// <returns>An <c>mdi:</c> name, or <c>null</c> when the app is not known.</returns>
    public static string? SuggestForApp(string? name, string? executable)
    {
        string stem = StemOf(executable);
        string display = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (stem.Length == 0 && display.Length == 0)
        {
            return null;
        }

        string[] tokens = (display + " " + stem).Split(
            [' ', '-', '_', '.', '(', ')', '/', '\\'],
            StringSplitOptions.RemoveEmptyEntries);
        string haystack = display + " " + stem;

        foreach ((string needle, bool exact, string icon) in AppRules)
        {
            bool hit = exact ? tokens.Contains(needle, StringComparer.Ordinal) : haystack.Contains(needle, StringComparison.Ordinal);
            if (hit)
            {
                return icon;
            }
        }

        return null;
    }

    private static string StemOf(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return string.Empty;
        }

        // The path may use either separator, whatever system the UI runs on.
        string path = executable.Trim().Trim('"');
        int cut = path.LastIndexOfAny(['/', '\\']);
        string file = cut >= 0 ? path[(cut + 1)..] : path;
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            file = file[..^4];
        }

        return file.ToLowerInvariant();
    }

    private static bool Matches(MdiIconEntry entry, string word) =>
        entry.MdiName.Contains(word, StringComparison.OrdinalIgnoreCase)
        || entry.Keywords.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static MdiIconEntry E(string name, string category, string preview, string keywords) =>
        new(name, category, preview, keywords);

    private static Dictionary<string, MdiIconEntry> BuildIndex()
    {
        var index = new Dictionary<string, MdiIconEntry>(Entries.Length, StringComparer.Ordinal);
        foreach (MdiIconEntry entry in Entries)
        {
            index[entry.MdiName] = entry;
        }

        return index;
    }
}
