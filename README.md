# MouseLock

> Dépôt **WindowLock** — l'exécutable, le dossier de réglages et l'icône s'appellent `MouseLock`.

Petit utilitaire Windows (icône dans la zone de notification) qui **enferme le curseur
sur l'écran où il se trouve tant qu'une touche est maintenue**. Pratique en multi-écran
pour ne plus sortir de l'écran de jeu / de travail par accident.

## Utilisation

1. Lancer `MouseLock.exe` → une icône d'écran apparaît près de l'horloge.
2. **Maintenir ALT** : le curseur est verrouillé sur l'écran où il se trouvait au moment
   de l'appui (icône verte). **Relâcher** : il redevient libre.

Double-clic sur l'icône = activer / désactiver rapidement.

## Menu (clic droit sur l'icône)

| Option | Effet |
| --- | --- |
| Active | coupe ou remet le module sans le quitter |
| Touche de maintien | Alt (défaut), Alt gauche, Alt droite, Ctrl, Maj, Windows, ScrollLock, Pause |
| Mode bascule | un appui verrouille, l'appui suivant déverrouille (au lieu du maintien) |
| Laisser passer Alt+Tab, Alt+F4… | si une de ces touches est pressée pendant le maintien, le verrou se suspend jusqu'au relâchement — évite de gêner les raccourcis |
| Démarrer avec Windows | ajoute / retire l'entrée `HKCU\...\CurrentVersion\Run` |
| Quitter | libère le curseur et ferme |

Les préférences sont enregistrées dans `%APPDATA%\MouseLock\settings.ini`.

## Recompiler

```
build.bat
```

Utilise `csc.exe` du .NET Framework 4.x déjà présent sur Windows 10/11 — aucune
dépendance, aucun SDK à installer. Sortie : `MouseLock.exe` (~16 Ko).

## Fonctionnement

Boucle de 12 ms : `GetAsyncKeyState` sur la touche choisie → au front montant,
`MonitorFromPoint` + `GetMonitorInfo` donnent le rectangle de l'écran courant, passé à
`ClipCursor`. Le rectangle est réappliqué à chaque tick (Windows libère le confinement
lors d'un changement de fenêtre au premier plan) et remis à `NULL` au relâchement, à la
sortie de l'application et dans le `finally` du `Main` (filet de sécurité si le processus
se termine anormalement).

Le processus est déclaré *per-monitor DPI aware* pour que les coordonnées ne soient pas
mises à l'échelle si les deux écrans n'ont pas le même facteur d'affichage.

## Limites connues

- Les jeux en plein écran exclusif gèrent eux-mêmes le curseur : le confinement n'a pas
  d'effet visible (il n'est de toute façon pas nécessaire). En fenêtré / sans bordure,
  ça marche.
- Une élévation UAC ou l'écran de verrouillage relâche le confinement (comportement
  Windows) ; il se réapplique au maintien suivant.
- Une seule instance à la fois (mutex).
