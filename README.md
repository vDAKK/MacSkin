<div align="center">

<img src="docs/icon.png" width="128" alt="MacSkin">

# MacSkin

**L'expérience macOS (Tahoe) sur Windows 11 — en gardant tes icônes Windows.**

Barre des menus · Dock avec loupe · Apps · Centre de contrôle · menus en verre dépoli · animations à la fréquence de ton écran

![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows11&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF-5C2D91)
![License MIT](https://img.shields.io/badge/licence-MIT-green)

</div>

---

MacSkin est une app Windows native (C# / WPF) qui remplace la barre des tâches et donne à tout le bureau l'allure de macOS : une barre des menus en haut, un Dock en bas, une vue **Apps** flottante, un **Centre de contrôle**, des menus translucides et les animations qui vont avec. Tout est **réversible** en un clic, et chaque fonctionnalité se désactive individuellement.

<p align="center"><img src="docs/desktop.jpg" width="900" alt="Bureau Windows 11 avec MacSkin : barre des menus et Dock"></p>
<p align="center"><sub>Windows 11 avec MacSkin — barre des menus transparente, Dock en verre dépoli, fond d'écran généré par MacSkin.</sub></p>

## 📸 Aperçu

<table>
  <tr>
    <td colspan="2" align="center"><img src="docs/dock.png" alt="Dock avec effet loupe"><br><sub><b>Dock</b> — loupe qui s'étale depuis le curseur, étiquettes, points des apps ouvertes</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="docs/menus.png" alt="Menus de la barre des menus"><br><sub><b>Barre des menus</b> — menus en verre dépoli, passage d'un menu à l'autre au survol</sub></td>
    <td align="center" width="50%"><img src="docs/control-center.png" width="300" alt="Centre de contrôle"><br><sub><b>Centre de contrôle</b> — Wi-Fi, Bluetooth, mode sombre, son, lecture en cours</sub></td>
  </tr>
  <tr>
    <td colspan="2" align="center"><img src="docs/apps.jpg" alt="Vue Apps"><br><sub><b>Apps</b> — toutes les apps, défilement inertiel, recherche instantanée</sub></td>
  </tr>
  <tr>
    <td colspan="2" align="center"><img src="docs/settings.png" width="640" alt="Réglages de MacSkin"><br><sub><b>Réglages</b> — chaque fonctionnalité s'active ou se désactive à chaud</sub></td>
  </tr>
</table>

## ✨ Fonctionnalités

### Barre des menus
- Transparente comme dans macOS 26 (ou en verre dépoli), police **Inter** (ou SF Pro si tu l'as installée).
- Nom de l'app au premier plan en gras, suivi des **vrais menus de l'app** :
  - apps Win32 classiques (7-Zip, Notepad++, Paint.NET…) : menus complets en verre dépoli, sous-menus, raccourcis, éléments cochés / grisés ;
  - Bloc-notes, apps WinUI / Qt / WPF, VS Code et Cursor : titres lus via UI Automation, un clic ouvre le menu de l'app ;
  - astuce VS Code / Cursor : `"window.menuBarVisibility": "toggle"` masque leur barre de menus ; MacSkin garde les titres en haut et la fait réapparaître (Alt) pour ouvrir le menu choisi ;
  - sinon, menus génériques **Fichier / Édition / Présentation / Fenêtre / Aide** qui envoient les raccourcis standard.
- Comportement macOS : premier clic pour ouvrir, puis **survol pour passer d'un menu à l'autre**, ouverture instantanée.
- **Tray** intégré : les icônes de notification de toutes les apps, à droite (clic gauche / droit / survol transmis à l'app). Les icônes système de Windows (son, réseau, batterie) sont masquées : MacSkin a les siennes.
- **Menus du tray en verre** : les menus Windows des icônes de notification sont repris en menus macOS (lus, fermés, puis rejoués hors écran au choix d'un élément).
- **Spotlight** (loupe ou **Alt+Espace**) : recherche instantanée dans les apps, les fichiers (index Windows) et le web, au clavier (↑ ↓ Entrée Échap).
- **Calendrier** au clic sur l'horloge, **choix de la sortie audio** dans le menu Son.
- Menus déroulants animés pour le **Wi-Fi** (liste des réseaux), le **son** et la **batterie** (sur les PC portables).
- **Centre de contrôle** : Wi-Fi, Bluetooth, mode sombre, volume, luminosité (écrans de portable), recopie d'écran, ancrage, capture, et la **lecture en cours** (pochette, précédent / lecture-pause / suivant).

### Dock
- Loupe fluide qui s'étale depuis le curseur, étiquettes, points sous les apps ouvertes, rebond au lancement.
- **Rebond d'alerte** quand une app demande ton attention.
- Icônes Windows conservées mais présentées en **squircle** façon macOS (clair, sombre ou originales).
- Verre dépoli = ton fond d'écran flouté, découpé à la forme du Dock (aucune bande autour).
- Glisser un `.exe` / raccourci pour l'épingler, glisser un fichier sur la Corbeille pour le supprimer, clic droit pour le menu de l'app.
- Masquage automatique, taille, agrandissement réglables.

### Apps (successeur du Launchpad)
- Fenêtre flottante centrée en verre dépoli (le bureau reste visible autour), toutes tes apps par ordre alphabétique.
- Défilement vertical **inertiel**, vue **grille** ou **liste** (classée par lettre), recherche instantanée.
- Fenêtre pré-rendue en arrière-plan : ouverture en **~20 ms**.

### Plusieurs écrans
- **Une barre des menus par écran** : celle de l'écran de l'app active est nette, les autres atténuées.
- **Un seul Dock qui suit la souris** : pousse le pointeur contre le bas d'un écran, le Dock y glisse. La place réservée reste sur l'écran principal (les fenêtres ne bougent jamais quand le Dock change d'écran, comme sur Mac).
- **Masquage auto façon macOS** (Ctrl+Alt+D) et Dock / barre cachés en **plein écran**, écran par écran.
- Apps, Spotlight, panneaux et alertes s'ouvrent sur l'écran où tu travailles.

### Fenêtres & bureau
- **Réduction dans le Dock** (effet d'échelle de macOS) et retour depuis l'icône.
- Bordures fines neutres et barres de titre unies.
- Menu macOS au **clic droit sur le bureau** (le clic droit sur une icône garde le menu Windows).
- Barre des tâches Windows masquée (le Dock et la barre des menus la remplacent), restaurable à tout moment.

### Performance
- Animations synchronisées sur la **fréquence réelle de l'écran** (ex. 144 Hz au lieu des 60 i/s de WPF).
- Icônes chargées et rendues sur un thread dédié, scan des fenêtres hors du thread UI.
- Binaire **précompilé (ReadyToRun)**, ~1 % d'un cœur au repos.

## 🚀 Installation

**Prérequis** : Windows 11 (seule version testée) et le [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) pour compiler (il inclut le runtime *.NET 8 Desktop* nécessaire pour lancer l'app).

```powershell
git clone https://github.com/vDAKK/MacSkin.git
cd MacSkin
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Le script compile un `MacSkin.exe` autonome, l'installe dans `%LOCALAPPDATA%\Programs\MacSkin`, crée les raccourcis (Bureau + menu Démarrer), active le lancement à l'ouverture de session et démarre l'app.
Options : `-NoAutostart`, `-NoDesktopShortcut`.

<details>
<summary>Compiler à la main</summary>

```powershell
dotnet publish -c Release -o publish
.\publish\MacSkin.exe
```
</details>

### Police SF Pro (facultatif)
MacSkin utilise **Inter** (libre, très proche). Pour le rendu exact de macOS, télécharge **SF Pro** sur le [site d'Apple](https://developer.apple.com/fonts/) (licence Apple à accepter), puis dépose les fichiers `.otf` (SF Pro Text de préférence) dans `%APPDATA%\MacSkin\Fonts` — Réglages → Apparence → *Ouvrir le dossier des polices*. MacSkin l'utilise au démarrage suivant. Les polices d'Apple ne sont pas fournies avec MacSkin.

## 🎛️ Utilisation

| Action | Comment |
|---|---|
| Ouvrir les **réglages** | Logo Windows (barre des menus) → *Préférences MacSkin…*, ou relancer MacSkin |
| Ouvrir **Apps** | Icône *Apps* du Dock |
| Épingler une app | La glisser sur le Dock, ou clic droit → *Garder dans le Dock* |
| Quitter | Logo Windows → *Quitter MacSkin* |
| **Tout restaurer** | Réglages → Général → *Tout restaurer et quitter* |

Les réglages (style **Réglages Système**) permettent d'activer / désactiver chaque élément à chaud : barre des menus, tray, Dock, masquage de la barre des tâches, bordures, réduction animée, menu du bureau, style des icônes, mode clair / sombre…

### Mises à jour
MacSkin vérifie les releases GitHub au démarrage puis toutes les 6 heures, télécharge le nouveau `MacSkin.exe` (vérifié par SHA-256), le remplace et redémarre. Désactivable dans Réglages → À propos, avec un bouton *Rechercher les mises à jour…*.
Publier une version : `git tag v1.3.0 && git push origin v1.3.0` — le workflow GitHub Actions compile et crée la release.

### En cas de souci
`scripts\Restaurer Windows.cmd` (copié aussi dans le dossier d'installation) remet la barre des tâches, l'animation de réduction de Windows et ton fond d'écran d'origine.
Réglages et journal : `%APPDATA%\MacSkin\`.

## ⚠️ Limites connues

Ce que Windows ne permet pas de modifier depuis une app externe :
- **Rayon des coins des fenêtres** fixé à 8 px par Windows 11 (et coins carrés sur les fenêtres agrandies).
- **Boutons des fenêtres** : réduire / agrandir / fermer restent ceux de Windows. Beaucoup d'apps (navigateurs, VS Code, Discord…) dessinent elles-mêmes leur barre de titre, ce qui empêche de les remplacer proprement par des boutons façon macOS.
- Pas d'effet « génie » : la réduction utilise l'effet d'échelle de macOS.

## 🧩 Architecture

| Fichier | Rôle |
|---|---|
| `MenuBarWindow.*` | Barre des menus, suivi de l'app active, menus, tray |
| `AppMenus.cs` | Lecture des menus de l'app active (menus Win32, UI Automation) |
| `Updater.cs` | Mises à jour automatiques depuis les releases GitHub |
| `Spotlight.cs` | Recherche Spotlight (apps, fichiers, web) |
| `TrayMenus.cs` | Menus des icônes du tray en verre (interception des menus Win32) |
| `MacAlert.cs` | Alertes façon macOS (remplacent les boîtes de dialogue Windows) |
| `Dock.cs` | Dock : rendu, loupe, rebonds, épinglage, glisser-déposer |
| `Launchpad.cs` | Vue *Apps* (pré-rendue, défilement inertiel, recherche) |
| `Panels.cs` | Centre de contrôle et menus Wi-Fi / Son / Batterie, verre des menus |
| `MacWindows.cs` | Effet d'échelle à la réduction (miniatures DWM) |
| `WindowStyler.cs` | Bordures et couleurs des barres de titre des fenêtres |
| `Tray.cs` | Icônes de notification via ManagedShell |
| `DesktopMenu.cs` | Menu du clic droit sur le bureau (hook souris bas niveau) |
| `IconStyler.cs` · `IconWorker.cs` | Icônes squircle rendues hors du thread UI |
| `FrameRate.cs` | Animations à la fréquence réelle de l'écran |
| `SettingsWindow.*` | Réglages façon *Réglages Système* |

## 🙏 Crédits

- Police [Inter](https://rsms.me/inter/) — SIL Open Font License 1.1
- [ManagedShell](https://github.com/cairoshell/ManagedShell) — Apache 2.0 (zone de notification)
- Inspiré de macOS. Fond d'écran et icônes de l'app générés par MacSkin.

## ⚖️ Avertissement

MacSkin est un projet indépendant, non affilié à Apple Inc. ni à Microsoft. *macOS*, *Launchpad* et *SF Pro* sont des marques d'Apple Inc. ; aucune ressource d'Apple (icônes, polices, fonds d'écran) n'est incluse.

## 📄 Licence

[MIT](LICENSE)
