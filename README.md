# Moniteur PC

Petit widget Windows qui affiche la charge et la température du processeur, des cartes graphiques et du SSD, plus la mémoire utilisée.

## Installation

1. Télécharge **[Moniteur.exe](https://github.com/kevinhisoka/moniteur-pc/releases/download/v1.0.1-beta/Moniteur.exe)**.
2. Lance-le et réponds **Oui**, puis accepte la demande de droits de Windows et suis l'installation du pilote PawnIO.

Le widget s'affiche en haut à droite. Pour l'utiliser sans rien installer, réponds **Non**.

Si Windows affiche « Windows a protégé votre ordinateur », clique sur **Informations complémentaires**, puis **Exécuter quand même** : le programme n'est pas signé. Si ton antivirus signale le fichier comme une menace, n'ignore pas l'alerte : [signale-la ici](https://github.com/kevinhisoka/moniteur-pc/issues).

Il faut Windows 10 ou 11 en 64 bits, et Internet pendant l'installation.

### Ce que fait l'installation

- Elle copie le programme dans `C:\Program Files\Moniteur PC`.
- Elle télécharge le pilote [PawnIO](https://github.com/namazso/PawnIO.Setup/releases) depuis son site officiel, vérifie son empreinte, puis lance son installation. C'est lui qui permet de lire les températures précises.
- Elle ajoute un raccourci dans le menu Démarrer.

Le widget ne se lance pas avec Windows, sauf si tu coches **Lancer au démarrage de Windows** par clic droit.

PawnIO accède directement au matériel : certains antivirus ou anti-triches de jeux peuvent le refuser. Dans ce cas, réponds **Non** au premier lancement : le widget marche sans rien installer, avec des mesures moins complètes.

## Utilisation

- Glisse le widget pour le déplacer : il garde sa position.
- Clic droit : premier plan, lancement au démarrage, installer ou désinstaller, quitter.

| Affichage | Sens |
|---|---|
| `54 °C` | température précise |
| `~54 °C` | température approchée, capteur de Windows |
| `—` | mesure indisponible sur ce PC |
| `veille` | la carte NVIDIA est endormie |
| orange, puis rouge | composant chaud, puis très chaud |

- **GPU intégré :** la ligne n'apparaît que pour les processeurs AMD avec puce graphique intégrée.
- **RAM :** la température demande des barrettes équipées d'un capteur, presque toujours en DDR5, parfois en DDR4. Sur certains portables, ce capteur existe mais reste inaccessible.
- **SSD :** seul le premier disque est lu.

## Désinstallation

Clic droit sur le widget, **Désinstaller…**, ou bien Paramètres de Windows, Applications. Le pilote PawnIO se retire séparément, au même endroit.

## Compiler soi-même

Le compilateur est déjà fourni avec Windows.

1. Télécharge ce projet (**Code**, **Download ZIP**) et `LibreHardwareMonitor.zip` 0.9.6 sur [sa page officielle](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6).
2. Dans le dossier du projet, crée un dossier `capteurs` et copies-y ces fichiers : `LibreHardwareMonitorLib.dll`, `RAMSPDToolkit-NDD.dll`, `HidSharp.dll`, `DiskInfoToolkit.dll`, `BlackSharp.Core.dll`, `System.Memory.dll`, `System.Buffers.dll`, `System.Numerics.Vectors.dll`, `System.Runtime.CompilerServices.Unsafe.dll`.
3. Lance `compiler.cmd`.

Autocontrôle : `cmd /c "Moniteur.exe --test | more"`

## Licences des composants

Voir [LICENCES-TIERS.md](LICENCES-TIERS.md).
