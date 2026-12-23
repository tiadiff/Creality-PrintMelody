# PrintMelody 1.7 · Guida rapida

*Creality SPARKX Melody Studio* compone i tre suoni della stampante **Creality SPARKX i7** (inizio stampa, fine stampa e avviso), te li fa ascoltare sul PC e li installa sulla stampante in rete al posto delle melodie di serie. È uno strumento della comunità, non affiliato a Creality né approvato da Creality.

![Lo studio in italiano: Greensleeves in 6/8 con la nota in levare e i nomi delle note Do Re Mi](screenshots/studio-it.png)

## Cosa serve

- Windows 10 o 11 a 64 bit. Lo ZIP della versione contiene tutto: estrai `SparkXMelodyStudio.exe` e avvialo, senza installare .NET.
- Una SPARKX i7 con l'accesso root attivo (*Settings > Root access* nel menu della stampante), nella stessa rete locale del PC.
- Facoltativi: un microfono, per canticchiare una melodia o calibrare l'anteprima *Buzzer*, e una tastiera MIDI.

## Primo avvio

Al primo avvio parte un **tour guidato** di 19 passi in sei capitoli: lo studio si oscura tranne la parte spiegata, che resta utilizzabile. Lo riavvii da **?** → *Tour dello studio*. Sempre da **?** scegli la lingua (come Windows, English o Italiano) e i nomi delle note (Do Re Mi oppure C D E). Il lavoro si salva da solo e **Ctrl+Z** annulla ogni passo.

## Tre slot, tre suoni

Le schede **INIZIO · M1**, **FINE · M2** e **AVVISO · M3** in alto sono i tre suoni della stampante; ognuna mostra la durata e una miniatura della melodia, con un asterisco se ci sono modifiche non salvate in un file. **Ctrl+1**, **Ctrl+2** e **Ctrl+3** passano da uno slot all'altro, e ogni slot ha la sua cronologia di annullamento.

## Comporre

- **Libreria**: 42 melodie integrate più i tuoi file. ✓ indica i brani verificati nota per nota su una trascrizione pubblicata, con la maggior parte delle note tra Do5 e Do6, dove il cicalino suona più forte; un'etichetta come «3/4» o «6/8» accanto al nome ne indica il tempo. Passando il mouse su una melodia ne vedi tempo, durata, levare ed estensione; scrivendo un tempo come 6/8 nella ricerca trovi i brani in quel tempo. Il pulsante tondo e **Ascolta** fanno solo sentire la melodia; doppio clic o **Carica** la copiano nello slot attivo e **Ctrl+Z** la toglie.
- **Disegna** (F2) mette le note e le allunga, **Seleziona** (F3) ne sceglie più di una, **Taglia** (F4) le divide. **GRIGLIA** fissa il passo; la scala con **Blocca** limita le nuove note alla scala scelta.
- **Riproduci** (o Spazio) suona lo slot; **Loop** lo ripete, **Click** (Ctrl+M) accende il metronomo, **BPM** e **Tap** fissano il tempo.
- Il pulsante accanto a **Tap** mostra l'**indicazione di tempo** dello slot, per esempio «3/4 ▾». Cliccalo per scegliere 2/4, 3/4, 4/4, 5/4, 6/8, 9/8, 12/8, 3/8 o 2/2, oppure il **levare** in mezzi movimenti, per i brani che cominciano prima del primo tempo. Griglia, righello, orologio, metronomo, spartito ed esportazioni seguono le battute; ogni scelta si annulla con **Ctrl+Z**.
- Il pulsante del suono passa da **Soft** a **Piezo** a **Buzzer**: *Buzzer* imita il cicalino della stampante e si calibra con un microfono (`⋯` → *Calibra l'anteprima Buzzer con un microfono…*).
- **Ctrl+K** apre le azioni rapide, **F1** l'elenco completo delle scorciatoie.

## Creare in altri modi: il menu Crea

- *Registra dal vivo con il metronomo…*: dopo un conteggio di battute intere nel tempo dello slot (3 clic in 3/4, 4 in 4/4, con il primo tempo più acuto) suoni con i tasti Z–M e Q–I del PC o con una tastiera MIDI, fino a 60 secondi. Le note suonate durante il conteggio diventano il levare; dopo **Stop** puoi cambiare la griglia senza suonare di nuovo.
- *Canticchia o fischietta una melodia…*: fino a 15 secondi dal microfono, una nota alla volta, scritti nel tempo dello slot.
- *Estrai melodia da WAV…*: segni da 0,5 a 15 secondi sulla forma d'onda e confronti l'audio con le note trovate; se il passaggio ha un battito regolare, la finestra propone BPM e griglia.
- Importa MIDI, MusicXML, ABC, RTTTL e G-code M300, anche trascinando il file sulla finestra. *Variazione di questo slot · stesso ritmo* cambia alcune note interne e conserva ritmo e battute.

## Spartito ed esportazioni

**Esporta → Spartito…** mostra lo slot sul pentagramma, nel suo tempo e con l'eventuale battuta in levare, con i nomi delle note sotto. L'armatura di chiave, dopo la chiave di violino, è quella che lascia meno alterazioni da leggere; gli altri tasti neri in genere prendono il diesis se la nota seguente è un semitono sopra e il bemolle se è un semitono sotto. **Ascolta** segue le note mentre suonano, **Salva con nome…** crea un PNG o un PDF e **Stampa…** lo manda a una stampante di Windows. Lo stesso menu **Esporta** salva MIDI, MusicXML, ABC, RTTTL, G-code M300 per stampanti Marlin o Klipper, lo script shell e il WAV: *WAV con note modificabili* conserva note, pause, BPM e indicazione di tempo, così lo studio lo riapre esatto.

## Installare sulla stampante

1. Lascia vuoto **IP** per il rilevamento automatico, oppure usa **Trova** o scrivi l'indirizzo. Inserisci **UTENTE** (root) e **PASSWORD**, oppure attiva l'accesso con chiave (`⋯` → *Accedi con una chiave invece della password…*). Al primo collegamento verifica l'impronta SSH della stampante prima di confermare.
2. **Installa slot** invia lo slot attivo, **Installa pacchetto** tutti gli slot non vuoti; uno slot vuoto lascia invariato il suono della stampante. Prima della prima modifica lo studio salva lo script originale in `/mnt/UDISK/audio_backup/beep_sound.sh.orig`.
3. **Prova** suona il suono installato; **Maiusc+clic** su **Prova** suona la bozza senza installarla. **Leggi** mostra cosa c'è sulla stampante e lo può riportare nell'editor.
4. Durante una stampa ogni operazione è bloccata. `⋯` → *Ripristina i suoni originali Creality…* rimette lo script di serie.

Nel menu `⋯` trovi anche le **Ore di silenzio** (i suoni installati tacciono nelle ore scelte, **Prova** li suona comunque), *Avvisami su questo PC quando una stampa finisce* e la *Cronologia installazioni*.

## Buone pratiche

- Le note sotto i 10 ms non si possono installare e l'editor le mostra in ambra; sotto i 40 ms suonano come clic. Il cicalino suona più forte tra Do5 e Do6 (*Centra nella zona migliore* ci sposta la melodia) e i suoni oltre i 15 secondi possono stancare.
- La password non viene salvata né inviata durante il rilevamento, e il registro delle operazioni (**?** → *Apri il registro operazioni*) non contiene password.
- Ogni azione sulla stampante controlla prima lo stato della stampa e si ferma se una stampa è in corso o in pausa.

## Scorciatoie principali

| Tasti | Azione |
| --- | --- |
| Spazio | Riproduci o metti in pausa |
| Ctrl+Z · Ctrl+Y | Annulla · ripeti |
| Ctrl+1 · Ctrl+2 · Ctrl+3 | Slot INIZIO · FINE · AVVISO |
| Ctrl+O · Ctrl+S | Apri · salva una melodia |
| Ctrl+Maiusc+O · Ctrl+Maiusc+S | Apri · salva il pacchetto dei tre slot |
| F2 · F3 · F4 | Disegna · Seleziona · Taglia |
| Su · Giù (con Maiusc: un'ottava) | Trasponi la selezione |
| Ctrl+M | Metronomo |
| Maiusc+F | Adatta la vista a tutta la partitura |
| Ctrl+K · F1 | Azioni rapide · scorciatoie |
