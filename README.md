# Moniteur PC

Petit widget Windows qui affiche la charge et la température du processeur, des cartes graphiques et du SSD, plus la mémoire utilisée. Léger, sans installation.

## Tutoriel

Il faut Windows 10 ou 11 en 64 bits. Le compilateur est déjà fourni avec Windows.

### 1. Récupérer le projet

Sur cette page, clique sur **Code**, puis **Download ZIP**. Extrais le ZIP dans un dossier, par exemple `Documents\Moniteur`.

### 2. Ajouter la bibliothèque de capteurs

1. Télécharge `LibreHardwareMonitor.zip` (version 0.9.6) sur [la page officielle](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6) et extrais-le.
2. Dans le dossier du projet, crée un dossier nommé `capteurs`.
3. Copie dedans ces neuf fichiers :
   - `LibreHardwareMonitorLib.dll`
   - `RAMSPDToolkit-NDD.dll`
   - `HidSharp.dll`
   - `DiskInfoToolkit.dll`
   - `BlackSharp.Core.dll`
   - `System.Memory.dll`
   - `System.Buffers.dll`
   - `System.Numerics.Vectors.dll`
   - `System.Runtime.CompilerServices.Unsafe.dll`

### 3. Créer le programme

Double-clique sur `compiler.cmd`. Le fichier `Moniteur.exe` apparaît dans le dossier.

### 4. Utiliser le widget

- Double-clique sur `Moniteur.exe`.
- Glisse le widget pour le déplacer : il garde sa position.
- Clic droit : premier plan, lancement au démarrage de Windows, quitter.

Pour l'installer sur un autre PC, copie `Moniteur.exe` et le dossier `capteurs` ensemble.

### 5. Si la température du processeur manque ou affiche « ~ »

Le « ~ » indique une valeur approchée fournie par Windows. Pour une valeur précise :

1. Place `Moniteur.exe` et `capteurs` dans `C:\Program Files\Moniteur`. Le widget tournera en administrateur : dans ce dossier, un autre programme sans droits ne peut pas remplacer ses fichiers.
2. Installe le pilote [PawnIO](https://github.com/namazso/PawnIO.Setup/releases). Il accède directement au matériel : certains antivirus ou anti-triches peuvent le refuser.
3. Lance le widget, puis clic droit, **Relancer en administrateur (température précise)**.
4. Coche ensuite **Lancer au démarrage de Windows** pour garder ce mode à chaque démarrage.

## Que signifie l'affichage ?

| Affichage | Sens |
|---|---|
| `54 °C` | température précise |
| `~54 °C` | température approchée, capteur de Windows |
| `—` | mesure indisponible sur ce PC |
| `veille` | la carte NVIDIA est endormie |
| orange, puis rouge | composant chaud, puis très chaud |

La ligne « GPU intégré » n'apparaît que pour les processeurs AMD avec puce graphique intégrée. Seul le premier disque est lu.

## Dépannage

Dans un terminal ouvert dans le dossier, cette commande affiche les mesures lues :

```
cmd /c "Moniteur.exe --test | more"
```

## Licences

LibreHardwareMonitor est distribué sous licence MPL 2.0. Ses fichiers ne sont pas inclus dans ce dépôt.
