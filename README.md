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

MacSkin est une app Windows native (C# / WPF) qui remplace la barre des tâches et donne à tout le bureau l'allure de macOS : une barre des menus en haut, un Dock en bas, une vue **Apps** plein écran, un **Centre de contrôle**, des menus translucides et les animations qui vont avec. Tout est **réversible** en un clic, et chaque fonctionnalité se désactive individuellement.

<p align="center"><img src="docs/wallpaper.jpg" width="720" alt="Fond d'écran généré par MacSkin"></p>
<p align="center"><sub>Fond d'écran original généré par MacSkin au premier lancement.</sub></p>

## ✨ Fonctionnalités

### Barre des menus
- Transparente comme dans macOS 26 (ou en verre dépoli), police **Inter** (ou SF Pro si tu l'as installée).
- Nom de l'app au premier plan en gras, menus **Fichier / Édition / Présentation / Fenêtre / Aide** qui envoient les vrais raccourcis à l'app active.
- Comportement macOS : premier clic pour ouvrir, puis **survol pour passer d'un menu à l'autre**, ouverture instantanée.
- **Tray** intégré : les icônes de notification de toutes les apps, à droite (clic gauche / droit / survol transmis à l'app).
- Menus déroulants animés pour le **Wi-Fi** (liste des réseaux), le **son**, la **batterie**.
- **Centre de contrôle** : Wi-Fi, Bluetooth, mode sombre, luminosité, volume, recopie d'écran, ancrage, capture, et la **lecture en cours** (pochette, lecture/pause, suivant).

### Dock
- Loupe fluide qui s'étale depuis le curseur, étiquettes, points sous les apps ouvertes, rebond au lancement.
- **Rebond d'alerte** quand une app demande ton attention.
- Icônes Windows conservées mais présentées en **squircle** façon macOS (clair, sombre ou originales).
- Verre dépoli = ton fond d'écran flouté, découpé à la forme du Dock (aucune bande autour).
- Glisser un `.exe` / raccourci pour l'épingler, glisser un fichier sur la Corbeille pour le supprimer, clic droit pour le menu de l'app.
- Masquage automatique, taille, agrandissement réglables.

### Apps (successeur du Launchpad)
- Plein écran sur ton fond d'écran flouté, toutes tes apps par ordre alphabétique.
- Défilement vertical **inertiel**, vue **grille** ou **liste** (classée par lettre), recherche instantanée.
- Fenêtre pré-rendue en arrière-plan : ouverture en **~20 ms**.

### Fenêtres & bureau
- **Réduction dans le Dock** (effet d'échelle de macOS) et retour depuis l'icône.
- Bordures fines neutres et barres de titre unies.
- Menu macOS au **clic droit sur le bureau** (le clic droit sur une icône garde le menu Windows).
- Boutons rouge / jaune / vert *(expérimental, désactivé par défaut)*.

### Performance
- Animations synchronisées sur la **fréquence réelle de l'écran** (ex. 144 Hz au lieu des 60 i/s de WPF).
- Icônes chargées et rendues sur un thread dédié, scan des fenêtres hors du thread UI.
- Binaire **précompilé (ReadyToRun)**, ~1 % d'un cœur au repos.

## 🚀 Installation

**Prérequis** : Windows 11 (ou 10 récent) et le [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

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

## 🎛️ Utilisation

| Action | Comment |
|---|---|
| Ouvrir les **réglages** | Logo Windows (barre des menus) → *Préférences MacSkin…*, ou relancer MacSkin |
| Ouvrir **Apps** | Icône *Apps* du Dock |
| Épingler une app | La glisser sur le Dock, ou clic droit → *Garder dans le Dock* |
| Quitter | Logo Windows → *Quitter MacSkin* |
| **Tout restaurer** | Réglages → Général → *Tout restaurer et quitter* |

Les réglages (style **Réglages Système**) permettent d'activer / désactiver chaque élément à chaud : barre des menus, tray, Dock, masquage de la barre des tâches, bordures, réduction animée, menu du bureau, style des icônes, mode clair / sombre…

### En cas de souci
`scripts\Restaurer Windows.cmd` (copié aussi dans le dossier d'installation) remet la barre des tâches, l'animation de réduction de Windows et ton fond d'écran d'origine.
Réglages et journal : `%APPDATA%\MacSkin\`.

## ⚠️ Limites connues

Ce que Windows ne permet pas de modifier depuis une app externe :
- **Rayon des coins des fenêtres** fixé à 8 px par Windows 11 (et coins carrés sur les fenêtres agrandies).
- Les apps qui dessinent **leur propre barre de titre** (navigateurs, VS Code, Discord…) gardent leurs onglets / logo à gauche : les feux ne peuvent pas y être placés à gauche sans masquer leur contenu.
- Pas d'effet « génie » : la réduction utilise l'effet d'échelle de macOS.
- Un seul écran (l'écran principal) est géré pour l'instant.

## 🧩 Architecture

| Fichier | Rôle |
|---|---|
| `MenuBarWindow.*` | Barre des menus, suivi de l'app active, menus, tray |
| `Dock.cs` | Dock : rendu, loupe, rebonds, épinglage, glisser-déposer |
| `Launchpad.cs` | Vue *Apps* (pré-rendue, défilement inertiel, recherche) |
| `Panels.cs` | Centre de contrôle et menus Wi-Fi / Son / Batterie, verre des menus |
| `MacWindows.cs` | Effet d'échelle à la réduction (miniatures DWM) |
| `TitleBars.cs` · `WindowStyler.cs` | Barres de titre et bordures des fenêtres |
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
