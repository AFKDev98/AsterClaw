# Aster 1.3.6 sulla MSI Claw 8 EX AI+

Questa è un'integrazione sperimentale. Usa il Control Center di Aster anche sul desktop. Non modifica Gaming Mode di Windows, Game Bar, i programmi di avvio, i servizi, i driver o la shell. Prima di scegliere Aster come shell prova i controlli in modalità desktop e verifica il ritorno alle impostazioni iniziali.

## Pulsanti fisici e mouse software

Sul modello CG3EM con scheda MS-1T91 premi brevemente **Quick Settings**. Aster prova ad aprire il proprio Centro di controllo con la stessa gestione del focus di Home. Il tasto dedicato non usa Win+G e ignora la preferenza che assegna Home a Game Bar nei giochi Xbox. Non serve avviare Explorer. Per cambiare tasto vai in **Impostazioni rapide → Prestazioni → Pulsante Centro di controllo**. Scegli **MSI Center M** per provare l'altro tasto fisico oppure disattiva il collegamento. Il nome indica il pulsante, puoi tenere il software MSI disabilitato. Come alternativa configura la combinazione View + Menu per Home nelle impostazioni dei dispositivi.

Con **Quick Settings** assegnato al pannello, una pressione breve di **MSI Center M** alterna il mouse software e i comandi del controller per il programma in primo piano. Nelle impostazioni rapide puoi disattivare **Prestazioni → Pulsante MSI Center M → Mouse / controller**. Se assegni il pannello al tasto MSI, questo apre solo il pannello. L'opzione di spegnimento del collegamento principale disabilita entrambi.

Nel menu di OptiScaler aperto sopra il gioco, premi MSI dopo aver aperto il menu e rilascia gli stick per un istante. Muovi il puntatore con lo stick destro, scorri con il sinistro, fai clic con LB e clic destro con RB. R3 nasconde o mostra i suggerimenti. Premi di nuovo MSI prima di riprendere la partita. Il pulsante non apre OptiScaler. Il gioco e il menu sovrapposto condividono un processo, quindi chiudere solo il menu non annulla la scelta.

Aster usa il suo mouse software per il programma attivo e non commuta la modalità HID della console. Le finestre di Aster conservano la navigazione nativa e il Centro di controllo aperto non passa il comando al gioco. L'avvio di un gioco non attiva la modalità mouse. Dove Aster offre già il mouse, il primo tocco lo spegne e il secondo ripristina i comandi abituali. Il profilo con i dorsali si applica al mouse attivato manualmente su una finestra priva di controlli dedicati. Il mouse software non esclude il controller fisico dai giochi che lo leggono direttamente.

Aster ascolta temporaneamente `MSI_Event` in `root\wmi` e scarta le ripetizioni entro 300 ms. Se Windows nega l'accesso, tenta la stessa lettura tramite l'attività di Aster già autorizzata. L'ascolto si interrompe con la chiusura del programma, in sospensione e quando disattivi il collegamento. Il log riporta `Claw: MSI_Event listening` quando la sottoscrizione è pronta, poi `quick` o `center` per i soli eventi riconosciuti. La sottoscrizione da sola non conferma il codice del tasto.

Il codice `0x220029` per MSI Center M è documentato da [ClawConfigurator](https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/src/Helper/ButtonListener.cs). La corrispondenza Quick Settings con `0x58` deriva dalla [mappatura della famiglia Claw](https://github.com/Valkirie/HandheldCompanion/blob/main/HandheldCompanion/Devices/MSI/ClawA1M/ClawA1M.Input.cs) e va verificata sulla 8 EX. Aster riconosce solo `0x58`, `0x220058`, `0x29` e `0x220029`. Se manca la risposta, puoi leggere il prossimo evento in PowerShell come amministratore. Premi solo il tasto da verificare entro 15 secondi e ripeti per l'altro tasto. Il comando non scrive sul dispositivo.

```powershell
$w = [System.Management.ManagementEventWatcher]::new('\\.\root\wmi','SELECT * FROM MSI_Event')
$w.Options.Timeout = [TimeSpan]::FromSeconds(15)
try { '0x{0:X}' -f $w.WaitForNextEvent().MSIEvt } finally { $w.Dispose() }
```

## Cosa si può controllare

Apri il Control Center con Home o Tab, poi le impostazioni rapide nella sezione Prestazioni. Puoi fissare le tessere come gli altri controlli di Aster. Per regolare i watt dal pannello compatto fissa anche la tessera Applica. Le modifiche agli slider sono locali fino alla conferma.

- **Potenza**. AI Engine è il profilo automatico. Endurance è il secondo profilo firmware. La regolazione di PL1 o PL2 seleziona Manuale. La coppia resta leggibile anche nei profili che la ignorano. PL1 va da 8 a 35 W, PL2 da 10 a 45 W, con almeno 2 W di distanza. Un solo registro vale per batteria e alimentatore.
- **Ventole**. Le due ventole hanno tabelle indipendenti e condividono la scelta tra Automatico e Personalizzato. Le fasce sono riposo sotto 47 °C e poi 47, 50, 57, 64, 71 e 78 °C. In automatico le percentuali memorizzate non indicano la velocità effettiva. Seleziona Personalizzato per modificare una fascia. Se il valore a riposo memorizzato è zero, l'anteprima lo sostituisce per ciascuna ventola con la percentuale della fascia a 47 °C. Controlla entrambe le tabelle prima di confermare. Aster ammette curve personalizzate positive e non decrescenti e conserva almeno 80% a 71 °C e 84% a 78 °C. Automatico restituisce il controllo al firmware e recupera le tabelle automatiche salvate se ancora pertinenti. Senza una copia iniziale valida viene modificato solo il flag. Per ripristinare lo zero a riposo, Aster verifica prima che il firmware sia tornato in automatico.
- **Applica** cambia il gruppo a livello globale. **Ripristina** recupera il valore iniziale registrato per quel gruppo, se il dispositivo riporta ancora l'ultima modifica di Aster. Le modifiche globali possono persistere dopo l'uscita. Ripristinale prima di disinstallare. Il registro locale è `claw-cg3em.json` nella cartella dati di Aster. Non modificarlo durante la prova.
- **Salva per questo gioco** applica il gruppo al gioco attivo più recente e lo riapplica al suo avvio. Alla chiusura tornano i valori globali se nessun altro li ha modificati. Rimuovi profilo di gioco elimina la scelta per quel gruppo. Alla ripresa e al cambio di alimentazione il pannello aggiorna le letture. Aster evita di imporre nuovamente un valore cambiato da un altro programma. Se Windows o il firmware lo azzerano, verifica prima di riapplicarlo.
- **XeSS FG**. La voce Applicazione elenca i nomi degli eseguibili noti dei giochi installati quando IGCL dichiara il supporto per applicazione. Globale e applicazione hanno memorie separate. Una modifica Intel è immediata e può richiedere il riavvio del gioco. Automatico delega al gioco. Ripristina recupera l'override precedente. Con la voce **XeSS FG (compatibilità)** la funzione 17 è presente e leggibile, ma il driver restituisce zero in `SupportedTypes`. Aster propone Automatico, 2×, 3× e 4× come possibili valori. Il campo `mask` indica le scelte di Aster. Con `compatibility=true` queste scelte non sono confermate dal driver. Aster scrive solo su richiesta e rilegge il valore nello stesso ambito. Una rilettura corretta conferma l'impostazione del driver, ma il gioco deve ancora produrre i fotogrammi. Una maschera parziale resta vincolante. Un profilo assente, un tipo ignoto, una lettura fallita o una maschera non nulla incoerente disabilitano la scrittura. Aster non crea profili mancanti e non passa al globale di nascosto. L'override richiede l'integrazione XeSS FG del gioco e una versione compatibile del driver. La [guida Intel](https://github.com/intel/xess/blob/main/doc/xess_fg_developer_guide_english.md#connect-with-xell) richiede XeLL funzionante. Verifica XeLL nel gioco. L'override non abilita XeSS Super Resolution e non avvia LSFG. Durante la prova disabilita l'avvio automatico di LSFG per quel gioco.

A1M e A2VM sono identificati ma non interrogati. Per abilitarli occorrono rilevazioni SMBIOS, schema WMI, pacchetti, soglie, limiti su rete e batteria e prove reversibili su ciascun modello. Anche un CG3EM con una scheda diversa resta escluso.

## Prova di sola lettura prima della build di Aster

Il diagnostico separato si compila con il compilatore .NET Framework x64 già usato dal setup. Questi comandi partono dalla cartella che contiene `package.json` e non richiedono Node o Rust.

```powershell
Push-Location src-tauri
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force target\claw-tests | Out-Null
& $compiler /nologo /platform:x64 /warnaserror /r:System.Management.dll /r:System.Web.Extensions.dll /main:ClawRead /out:target\claw-tests\ClawRead.exe claw\*.cs tests\ClawRead.cs
if ($LASTEXITCODE -eq 0) { & '.\target\claw-tests\ClawRead.exe' }
Pop-Location
```

Annota l'output. `power` contiene modalità, PL1 e PL2. `fans` contiene 0 per automatico o 1 per personalizzato, poi le sette percentuali della ventola 1 e le sette della ventola 2. Il diagnostico restituisce sempre `writable=false`. Con accesso negato verifica i permessi della sessione e l'esistenza della classe tramite `Get-CimClass -Namespace root/wmi -ClassName MSI_ACPI`. L'assenza della classe è diversa dall'accesso negato. Non installare né rimuovere software per aggirare un errore durante la prova. Il [riferimento sull'installazione](https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/docs/install.md) segnala che l'immagine Windows può essere priva della registrazione WMI di MSI.

ClawRead v2 indica con `Admin=True` se il processo ha privilegi amministrativi effettivi. Verifica prima la classe standard `Win32_OperatingSystem`, poi le classi MSI e la lettura delle istanze. Se anche la classe standard restituisce accesso negato, il problema interessa più di un provider. Se la classe standard è leggibile, annota il primo passaggio MSI che fallisce e il codice esadecimale. Un risultato `Admin=False` va ricontrollato da una finestra PowerShell aperta come amministratore. Il diagnostico non richiede elevazione automatica.

## Build di prova con GitHub Actions

Il workflow `.github/workflows/claw-windows.yml` usa il runner standard Windows x64 e limita il job ai fork pubblici. La base è [Aster 1.3.6](https://github.com/LoZazaMastro/Aster/commit/fbfcaa2fcf49353a92d2e9e2ba4f19893f8eb5ec). Il ramo di prova conserva il nome `claw-1.3.5` dopo il merge. Verificare che Actions sia abilitato nel fork prima del primo push. Ogni push a quel ramo avvia il job. L'avvio manuale tramite `workflow_dispatch` richiede che il workflow sia anche nel ramo predefinito.

Il checkout deve recuperare il file FFmpeg da Git LFS. La build si ferma se dimensione o hash differiscono dal puntatore verificato dal workflow. Solo nella copia temporanea sul runner, il job esclude dalla configurazione Tauri la risorsa esterna CemuReady-2.6. Aster può usare Cemu standard senza l'estensione di rilevamento del primo fotogramma TV. Il profilo di prova disabilita LTO e usa otto unità di compilazione per contenere la memoria richiesta da Rust.

Il job esegue i test Claw simulati, i test frontend dei controlli, la build frontend, i test Rust filtrati su `handheld`, la build MSI e il packaging originale. Se tutto riesce, il riepilogo di Actions offre per tre giorni un archivio con `Aster-Claw-Setup.exe` e `SHA256SUMS.txt`. Il setup di prova conserva l'identità di installazione di Aster e può interessare una versione già installata. Non viene installato né pubblicato come release dal workflow. Il runner non può verificare l'hardware della Claw.

## Build Windows x64

Servono Node con supporto per `stripTypeScriptTypes` e npm, Rust MSVC x64 con Cargo e rustfmt, Visual Studio Build Tools con C++ e Windows SDK, WebView2 e il compilatore .NET Framework x64. Il comando nativo Tauri evita la dipendenza dal runner cargo-xwin dello script `build:win`. La pipeline Windows compila `claw/*.cs` tramite `build.rs` e Tauri distribuisce `Claw/AsterClaw.exe` e la licenza. Su host di compilazione non Windows la compilazione automatica dell'helper è esclusa.

La configurazione originale richiede anche `../../work/package-resources/CemuReady-2.6` rispetto a `src-tauri`. Questa copia ZIP non la contiene. Per una build completa procurarsi la risorsa del progetto corrispondente a `src-tauri/cemu-ready-resource.json` e controllarne i file e gli hash. Gli altri percorsi in `bundle.resources` sono presenti. Evitare di distribuire una build con risorse mancanti.

```powershell
npm ci
npm run build
node --test src/handheldControls.test.mjs src/clawControls.test.mjs
cargo fmt --manifest-path src-tauri/Cargo.toml -- --check
cargo test --manifest-path src-tauri/Cargo.toml
npm run tauri build -- --no-bundle
```

Per creare l'MSI si usa `npm run tauri build`. Il setup di Aster usa `npm run setup:package -- -Msi "percorso\Aster.msi"` e PowerShell 7. La build locale non autorizza automaticamente l'accesso amministrativo. Per provare le scritture attraverso Aster serve la sua attività già autorizzata, con eseguibili installati in una directory protetta. Se manca, il pannello mostra quello che può leggere senza privilegi. Non eseguire l'intero launcher come amministratore.

I test simulati si eseguono con `.\src-tauri\tests\ClawTests.ps1`. Se la sessione rifiuta i file ps1 si possono usare direttamente i comandi seguenti senza cambiare la politica di esecuzione.

```powershell
Push-Location src-tauri
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force target\claw-tests | Out-Null
& $compiler /nologo /platform:x64 /warnaserror /r:System.Management.dll /r:System.Web.Extensions.dll /main:ClawTests /out:target\claw-tests\Tests.exe claw\*.cs tests\ClawTests.cs
if ($LASTEXITCODE -eq 0) { & '.\target\claw-tests\Tests.exe' }
Pop-Location
```

## Checklist manuale sulla Claw

Eseguire le prove di scrittura solo con il proprietario presente e dopo autorizzazione esplicita. Non lasciare più programmi a controllare contemporaneamente l'EC.

1. [ ] Restare sul desktop. Verificare che MSI Center M, ClawTweaks e altri gestori siano inattivi, inclusi gli helper. Controllare presa d'aria, alimentazione e monitoraggio di temperatura, giri e potenza del pacchetto CPU. Verificare che il Control Center e la modalità desktop siano accessibili.
2. [ ] Registrare BIOS, versione EC e driver, alimentazione, modalità, coppia in watt e ogni punto delle ventole. Confrontare pannello e diagnostico. Se i dati sono incompleti o incoerenti, fermarsi prima di scrivere.
3. [ ] Con un carico breve e ripetibile misurare il comportamento iniziale. Se è già attivo Manuale e PL1 supera 8 W, ridurlo di 1 W senza aumentare PL2. A 8/10 W entrambi i valori sono già al minimo. Per una prima prova reversibile autorizzata del solo PL2 usare 8/11 W, rileggere e ripristinare 8/10 W. La verifica del limite sostenuto richiede una prova separata su PL1. Interrompere se la temperatura cresce in modo anomalo o le ventole non rispondono.
4. [ ] Ripetere lo stesso carico e confrontare potenza sostenuta, picchi, frequenze e temperatura. Verificare il nibble 6. Una lettura coincidente dei watt non prova che il limite sia efficace. Se il carico non è limitato da PL1 o la variazione non è misurabile, registrare una prova inconcludente. Ripristinare e confrontare tutti i valori.
5. [ ] Con temperatura stabile aumentare di un punto percentuale una sola fascia compatibile con le vicine. Verificare entrambe le tabelle e il flag personalizzato. Provare Automatico, poi Ripristina e confrontare con la lettura iniziale. Non simulare guasti sull'EC fisico.
6. [ ] Verificare un profilo temporaneo con un gioco. Controllare l'uscita, il riavvio del gioco, la rimozione del profilo e il ripristino. Ripetere su batteria e alimentatore. Provare sospensione, ripresa, chiusura e riavvio di Aster e infine riavvio di Windows. Ricontrollare le impostazioni a ogni passaggio.
7. [ ] Su un titolo con XeSS FG e XeLL verificare separatamente Globale e applicazione, con LSFG spento. Annotare il valore iniziale e scegliere 3× in un solo ambito leggibile. Riaprire il pannello e controllare il valore. Riavviare il gioco se necessario, confrontare con il valore iniziale nella stessa scena e ripristinare. Con profilo assente controllare che il globale resti invariato. Verificare a parte il widget Lossless Scaling preesistente.
8. [ ] Solo dopo le verifiche desktop, se si sceglie Gaming Mode di Aster, ripetere l'apertura del Control Center senza Game Bar. Per il desktop usare il Control Center. All'accesso tenere premuto Esc o Shift. In emergenza tenere premuto Ctrl+Alt+Shift+D, come indicato nel README di Aster.
9. [ ] Avviare a freddo direttamente nella shell Aster senza Explorer, Game Bar o helper di terze parti. Provare una pressione di Quick Settings nella home e poi in un gioco, chiudere e controllare il ritorno degli input. Ripetere dopo la sospensione. Selezionare MSI Center M, poi disattivare il collegamento e verificare che la combinazione alternativa resti utilizzabile. Un passaggio dal desktop al Gaming Mode non verifica questo scenario.

10. [ ] Verificare in una finestra normale che MSI alterni il mouse e il controller. Ripetere nel menu di OptiScaler. Controllare scorrimento, clic, trascinamento, rilascio del clic passando al controller con LB premuto, e ritorno al gioco. Provare la disattivazione e verificare che una pressione di MSI non apra anche il pannello. Controllare gli input del gioco in una scena sicura.

## Contratti e limiti della verifica

- [ClawConfigurator, note hardware](https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/docs/hardware-notes.md) e [provider WMI](https://github.com/Stev3FrencH/ClawConfigurator/tree/fdb2e3acfbafe94a584425f1185a616d0e329c42/src/Hardware/Windows), MIT © 2026 Stev3FrencH. `root\wmi`, `MSI_ACPI`, parametro Data, `Package_32.Bytes` di 32 byte. Non c'è checksum aggiuntivo documentato per questi metodi. Il primo byte della risposta è lo stato. SlaveBattery 1 usa i byte 1 e 2 in watt. AP 0 usa il nibble basso del byte 3, con valori 1, 2 e 6. Fan 1 e 2 usano i byte 1–7. AP 1 usa il bit 7 del byte 1. Aster preserva gli altri campi AP e Fan e verifica ogni operazione con Get. Nessun HID, driver kernel o servizio aggiunto.
- L'attività elevata esistente serve una singola richiesta attraverso una pipe locale della sessione con ACL dell'utente, verifica dell'immagine dei due processi e impersonazione limitata a Identification. Il processo privilegiato ricontrolla identità, gruppo, valori e lettura attesa. Il rilevamento dei programmi concorrenti tramite nome non può riconoscere ogni programma o variante rinominata.
- [Handheld Companion](https://github.com/Valkirie/HandheldCompanion/blob/main/LICENSE.md) e [ClawTweaks](https://github.com/enterTheVoidCode/ClawTweaks/blob/main/LICENSING.md) sono stati consultati per confronto. Nessun codice o binario importato. Per [IGCL](https://intel.github.io/drivers.gpu.control-library/Control/api.html) si usano dichiarazioni di interoperabilità x64 e il runtime di sistema. Nessun header o binario Intel ridistribuito.
- Sulla Claw dell'utente, ClawRead v2 avviato come amministratore ha letto le due classi e tutti e cinque i pacchetti da 32 byte con stato 1. La lettura iniziale era Manuale 8/10 W con ventole automatiche ed entrambe le tabelle `[0,60,64,68,74,80,84]`. Questi dati sono un caso di test, non un valore universale. Il diagnostico imposta sempre `writable=false`. L'attività elevata di Aster, le scritture, il ripristino fisico e l'effetto sul consumo restano da verificare.
- Arc B390 con driver 32.0.101.9261 e ControlLib 1.3.315.0 espone la funzione 17 enum con valore globale 1, supporto per applicazione dichiarato e maschera 0. La query di esempio per `aster.exe` restituisce `CTL_RESULT_ERROR_DATA_NOT_FOUND`. Non sono state eseguite scritture IGCL.
