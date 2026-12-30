# Changelog

## [Unreleased]

### English
- **Cleaning that finishes the job**: Clean my PC now looks in far more places, on every drive: all browser profiles, game launchers, FiveM server downloads, old driver packages, Windows setup leftovers and more. Bigger downloads are listed but not ticked, so you decide.
- **Nothing left without a reason**: before cleaning you see which open programs hold their cache and can have them closed. Afterwards every group says what stayed and why, and one button deletes the rest at the next restart.
- **Uninstall, really**: after a program is removed, its folders, shortcuts, registry keys, startup entries, tasks, services and firewall rules are listed for you to pick. Folders go to the Recycle Bin, the rest is backed up.
- **Every tool checked against its promise**: services are really stopped, tweaks take effect at once and go back to your own earlier values, the icon cache is really rebuilt, and memory, disk health and repair results are reported as measured.
- **Security**: removed startup hijacks, Defender exclusions and driver services can be put back from the Undo Center. Files that could not be removed are named together with the program that holds them.
- **Privacy and network**: DNS and site blocking also cover IPv6, only the boxes you change are written, and the app says so when your Windows edition does not allow telemetry to be turned off completely.
- **The same numbers as Task Manager**: processor use is counted the way the Task Manager of your Windows does it, the disk value is the busiest disk instead of the average of all, and the graphics card shows its busiest engine. Every disk is listed by its letter, and cores and threads are told apart.
- **Speed test for every disk**: pick one drive or test them all, USB drives too. A drive that cannot be written to says so instead of showing the speed of another one.
- **Pages that stay up to date**: a page reads Windows again each time you open it and when you come back to the app, so a change made on another page or in Windows itself shows up. Rules and boxes you have not saved yet are kept.
- **What Windows really runs**: TPM, memory integrity, Defender and GPU scheduling come from Windows itself, the same on every page. Settings that Windows turned on by itself are marked as such.
- Fixed: a false warning about root certificates, network groups listed as devices, WMI links that were never read, and drivers missing from the driver list. The graphs on the Health page have a new way of drawing.

### Türkçe
- **Yarım kalmayan temizlik**: PC'mi Temizle artık bütün disklerde çok daha fazla yere bakıyor: tüm tarayıcı profilleri, oyun başlatıcıları, FiveM sunucu indirmeleri, eski sürücü paketleri, Windows kurulum artıkları ve daha fazlası. Büyük indirmeler listelenir ama işaretlenmez, karar senin.
- **Sebepsiz kalan dosya yok**: temizlikten önce hangi açık programların önbelleğini kilitlediğini görür, istersen kapattırırsın. Sonunda her grup neyin neden kaldığını söyler; kalanı tek düğmeyle bir sonraki yeniden başlatmada sildirebilirsin.
- **Gerçekten kaldırma**: program kaldırılınca geride kalan klasörler, kısayollar, kayıt defteri anahtarları, açılış girdileri, görevler, hizmetler ve güvenlik duvarı kuralları listelenir, sen seçersin. Klasörler Geri Dönüşüm Kutusu'na gider, gerisi yedeklenir.
- **Her araç verdiği söze göre denetlendi**: hizmetler gerçekten durduruluyor, ince ayarlar hemen etkili oluyor ve senin önceki değerlerine dönüyor, simge önbelleği gerçekten yenileniyor; bellek, disk sağlığı ve onarım sonuçları ölçüldüğü gibi gösteriliyor.
- **Güvenlik**: kaldırılan açılış ele geçirmeleri, Defender dışlamaları ve sürücü hizmetleri Geri Al Merkezi'nden geri getirilebiliyor. Silinemeyen dosyalar, onları kullanan programla birlikte söyleniyor.
- **Gizlilik ve ağ**: DNS ve site engelleme IPv6'yı da kapsıyor, yalnızca değiştirdiğin kutular yazılıyor; Windows sürümün telemetriyi tamamen kapatmaya izin vermiyorsa uygulama bunu söylüyor.
- **Görev Yöneticisi'yle aynı değerler**: işlemci kullanımı, Windows sürümünüzdeki Görev Yöneticisi nasıl sayıyorsa öyle sayılıyor. Disk değeri bütün disklerin ortalaması değil, en yoğun disk. Ekran kartı da en yoğun birimini gösteriyor. Her disk harfiyle ayrı yazılıyor, çekirdek ve iş parçacığı sayısı ayrı gösteriliyor.
- **Her disk için hız testi**: tek bir sürücüyü seçin ya da hepsini ölçün, USB diskler de var. Yazılamayan sürücü başka diskin hızını göstermek yerine bunu söylüyor.
- **Güncel kalan sayfalar**: bir sayfa her açıldığında ve uygulamaya geri döndüğünüzde Windows yeniden okunuyor. Başka sayfada ya da Windows'un kendisinde yapılan değişiklik görünüyor. Henüz kaydetmediğiniz kurallar ve kutular korunuyor.
- **Windows'ta gerçekten çalışan durum**: TPM, bellek bütünlüğü, Defender ve GPU zamanlaması Windows'un kendisinden okunuyor ve her sayfada aynı. Windows'un kendi açtığı ayarlar ayrıca belirtiliyor.
- Düzeltildi: kök sertifikalar için yanlış uyarı, cihaz gibi listelenen ağ grupları, hiç okunmayan WMI bağlantıları ve sürücü listesinde eksik kalan sürücüler. Sağlık sayfasındaki grafikler yeni bir yöntemle çiziliyor.

## [v1.4.0] - 2026-12-26

### English
- **A new look**: the whole app now looks like fosheptic.xyz, with a liquid metal drop on Home that moves and changes color with the state of your PC. It rests while you play, and slows down or stands still on a weak graphics card.
- **A Home page that answers**: "is my PC all right?" and "what should I do?" in one sentence, with a short list and one button for each thing.
- **Fewer places to look**: Security, Cleaning, Speed, System and Updates, each with a few pages. The tools for experts have their own place, and settings have a page. Nothing was removed.
- **Plainer words**: pages and cards say what they do. Lists load by themselves, and the buttons for a finding stand next to its details.
- **Small windows**: nothing is cut off any more.
- **Fixed**: the bar that shows how full a drive is stayed empty in Turkish.
- **Lighter**: going through the pages takes about half the processor time, and folder sizes are read about four times faster. The metal rests when nobody touches the PC for half a minute, and it is sharper than before.

### Türkçe
- **Yeni görünüm**: uygulamanın tamamı artık fosheptic.xyz gibi. Ana sayfada hareket eden ve bilgisayarının durumuna göre renk değiştiren bir sıvı metal var. Sen oynarken durur; zayıf ekran kartında yavaşlar ya da sabit kalır.
- **Cevap veren ana sayfa**: "bilgisayarım iyi mi?" ve "ne yapmalıyım?" sorularını tek cümleyle yanıtlar; altında kısa bir liste ve her iş için tek düğme vardır.
- **Daha az yer**: Güvenlik, Temizlik, Hız, Sistem ve Güncellemeler, her birinde birkaç sayfa. Uzman araçlarının kendi yeri, ayarların kendi sayfası var. Hiçbir özellik çıkarılmadı.
- **Daha sade dil**: sayfalar ve kartlar ne yaptıklarını söylüyor. Listeler kendiliğinden doluyor, bir bulgunun düğmeleri ayrıntısının yanında duruyor.
- **Küçük pencere**: artık hiçbir şey kesilmiyor.
- **Düzeltildi**: diskin ne kadar dolu olduğunu gösteren çubuk Türkçede hep boş kalıyordu.
- **Daha hafif**: sayfalar arasında gezmek yaklaşık yarı yarıya daha az işlemci harcıyor, klasör boyutları yaklaşık dört kat hızlı ölçülüyor. Bilgisayara yarım dakika dokunulmazsa sıvı metal dinleniyor; görüntüsü de öncekinden net.

## [v1.3.0] - 2026-12-25

### English
- **Clean my PC**: one page finds temporary files, old updates and caches, shows how much each holds, and deletes nothing until you say so.
- **Undo center**: every Windows setting the app has changed is in one list with its old value. The uninstaller offers to put them back too.
- **A more honest scan**: unfinished checks, or antivirus that is off, no longer end in "Clean", and "Unsigned" now means the signature was really checked. There are far fewer false alarms.
- **Safer tools**: actions that are hard to take back ask first, the duplicate finder selects nothing by itself, and long repairs can be cancelled.
- **Is this PC ready for my games?** See in plain words what Valorant, FACEIT, Battlefield 6 and others still need.
- **Numbers you can trust**: game ping, disk speed, sizes and sorting were wrong in places and have been fixed.
- **Easier to use**: a simple view, Turkish everywhere, a visible frame around the control you are on, and names for screen readers.
- **Lighter and more secure**: hardly any processor use in the tray, and web pages no longer open with administrator rights.

### Türkçe
- **PC'mi Temizle**: tek sayfa geçici dosyaları, eski güncellemeleri ve önbellekleri buluyor, ne kadar yer tuttuklarını gösteriyor ve sen onaylamadan hiçbir şey silmiyor.
- **Geri Al Merkezi**: uygulamanın değiştirdiği bütün Windows ayarları eski değerleriyle tek listede. Kaldırma programı da bunları geri almayı soruyor.
- **Daha dürüst tarama**: yarım kalan kontroller ya da kapalı antivirüs artık "Temiz" sonucu vermiyor; "İmzasız" da artık imzanın gerçekten kontrol edildiği anlamına geliyor. Yanlış alarmlar çok azaldı.
- **Daha güvenli araçlar**: geri alması zor işlemler önce soruyor, çift dosya bulucu kendiliğinden hiçbir şey seçmiyor, uzun onarımlar iptal edilebiliyor.
- **Bilgisayarım oyunlarıma hazır mı?** Valorant, FACEIT, Battlefield 6 ve diğerleri için neyin eksik olduğunu açıkça söylüyor.
- **Güvenebileceğin sayılar**: oyun ping'i, disk hızı, boyutlar ve sıralama yer yer yanlıştı, artık doğru.
- **Daha kolay kullanım**: sade görünüm, her yerde Türkçe, klavyeyle üzerinde olduğun düğmede görünür bir çerçeve ve ekran okuyucular için adlar.
- **Daha hafif ve daha güvenli**: tepside neredeyse hiç işlemci kullanmıyor; web sayfaları artık yönetici yetkisiyle açılmıyor.

### Details
#### English
- **Clean my PC**: one page looks at temporary files, old updates, crash records, browser and app caches and the Recycle Bin, shows how much each holds, and deletes nothing until you say so. Afterwards it reports what was really freed and what was skipped. Passwords, sign-ins and history are never touched. The home screen button uses the same rules.
- **Undo center**: every Windows setting the app has changed is in one list, with its old value. Put them back one by one or all together. The uninstaller now offers the same, so removing the app no longer leaves its settings behind.
- **A more honest scan**: checks that could not finish, or antivirus that is off, no longer end in "Clean". Network connections and kernel drivers are now collectors of their own (20 in total), collectors run in parallel, and one that runs out of time keeps what it found.
- **Fewer false alarms**: program updates and deleted programs make one notice instead of dozens, trusted folders and publishers are matched exactly, and programs built with Bun are not reported for their own temporary files.
- **Safer tools**: the duplicate finder selects nothing by itself, checks the copy it keeps and leaves app and game folders alone. Actions that are hard to take back ask first. Long repairs can be cancelled, and buttons cannot start the same job twice.
- **Quieter in the background**: the dock and overlay use less CPU, automatic RAM cleaning leaves the program you are using alone, and the graphics card fan returns to automatic after a crash.
- **Honest tweaks**: three settings with no proven benefit left the presets, and their texts say so. Discord, OBS and Steam are not slowed down by Game Mode.
- **Shareable reports**: HTML reports can be saved with names and paths hidden, and the command line gains `--export-html`, `--export-md` and `--save-baseline`.
- **Turkish everywhere**: scan findings, tool results and the installer now speak Turkish too.
- **Easier with a keyboard or screen reader**: the control you are on now has a visible frame, and every button, field and table has a name.
- **Simple view**: tick it at the bottom of the menu to hide the tabs meant for experts. Nothing is switched off, and Ctrl+K still opens every page.
- **Tidier pages**: empty tables, and the buttons that act on them, stay hidden until there is a result, long paths end in "…" and show in full on hover, and yellow only appears where something needs attention.
- **Fewer rights for others**: web pages, and the uninstallers of programs that are installed only for your account, now open with your own rights instead of this app's administrator rights. Before winget runs, its file is checked to be Microsoft's own.
- **App updates say what happened**: you see which app is being updated, and for each one that failed the reason in plain words. A failed check no longer looks like "0 updates".
- **"Verify file" checks the signature for real**: a signed program that was changed afterwards used to be shown as signed. Large files, USB scans and the clean preview no longer freeze the window.
- **Lists that show what is really there**: scheduled tasks stayed empty on some PCs, and the DNS page offered a dozen adapters that do not exist. Names with Turkish letters, browser extensions and cleaning targets are now readable.
- **Game ping that means something**: the "Valve" address was in Seoul for everyone. The test now finds the five Counter-Strike 2 regions closest to you. Windows Update also lists waiting drivers, and no longer claims a 90 GB download.
- **Leftover folders you can trust**: folders of Store apps, Steam games and portable programs you still use were listed as leftovers. Now only folders that nothing owns and that have not changed for 90 days appear.
- **Is this PC ready for my games?** The anti-cheat page says in plain words what Valorant, FACEIT, Battlefield 6, Call of Duty and others still need, and no longer calls memory integrity a must for everyone. DMA protection and graphics card memory are read correctly.
- **No alarm about Windows itself**: a WMI entry that every Windows has was listed as suspicious and could be deleted. It is now recognised and protected. The crash list names the program that crashed.
- **Defender off is said out loud**: on a PC where Defender is switched off the scan only reported "check did not finish". It now says that antivirus protection is off.
- **Tables sort properly**: a click on "Size" now puts 2 GB above 900 KB. Durations, dates and versions are sorted by value too, and a refreshed table keeps your order.
- **Small windows**: the header of Scan History, the fan curve text and the last column of tables no longer collapse.
- **Words instead of codes**: "High performance", "Yes" and "Windows 11 Pro 26H2" instead of "HighPerformance", "True" and "Microsoft Windows NT 10.0". Sizes use a decimal comma in Turkish.
- **"Needs review" now shows what**: the home page could ask you to check something while Findings was empty and the title bar said "Clean". Hints are listed in Findings now, and all three say the same.
- **Switching language changes everything**: lists that were already open, the signature guide and the file type list stayed in the old language.
- **Search finds what you see**: Ctrl+K lists every page and understands other words for them ("valorant", "firewall"), Turkish letters no longer matter, searches look at the words shown in your language and at file paths, and the uninstaller has a search box.
- **The allowlist works at once**: a finding you allow leaves the list right away instead of at the next scan, and comes back when you remove the rule.
- **Block a site**: the HOSTS table can take new lines and drop old ones now. It no longer lists Windows' own sample lines as rules that are off, and switching the language no longer throws away lines you had not saved.
- **Results follow the language**: what a tool wrote on the page changes with the language button too, including the rows of its tables and the decimal point.
- **Fewer notes, a clearer number**: programs in the temporary folder, deleted program files and other everyday traces are one note each kind instead of one per file, and the home page counts what needs checking instead of every note.
- **"Unsigned" means checked**: everything without a signature on record was called "Unsigned", even Steam or a USB device. The scan now reads the signature of programs in the history lists when they are still there, and the rest says "Not checked". On a test PC 432 "unsigned" records became 35.
- **Badge columns can be sorted**: Severity, Status and Classification react to a click on their header now; severity goes by importance, not by letter. Screen readers read a table row as its cells instead of program code.
- **Protected Windows processes are read properly**: csrss, lsass, antivirus and anti-cheat processes were shown as "Unsigned" because their file could not be read. The app now reads the file name in a way Windows allows, and says "Not readable" when it really cannot. Programs posing as system files behind such a wall are found too.
- **The disk test measures the disk**: the read speed came from Windows' memory cache and could be many times too high. The cache is left out now and the test is larger (256 MB).
- **Error log at hand**: if something went wrong, the update window has a button that shows the error log. An error in one tool no longer makes a running scan look finished.
- **Security**: edited quarantine records and setting backups can no longer make the app write to the Windows folder, delete another file or change unrelated registry values. A quarantined file that came from the Windows folder is given back on the desktop.

#### Türkçe
- **PC'mi Temizle**: tek sayfa; geçici dosyalara, eski güncellemelere, çökme kayıtlarına, tarayıcı ve uygulama önbelleklerine ve Geri Dönüşüm Kutusu'na bakıyor, her birinin ne kadar yer tuttuğunu gösteriyor ve sen onaylamadan hiçbir şey silmiyor. Sonunda gerçekten açılan alanı ve atlananları söylüyor. Parolalara, oturumlara ve geçmişe dokunmuyor. Ana sayfadaki düğme de aynı kurallarla çalışıyor.
- **Geri Al Merkezi**: uygulamanın değiştirdiği bütün Windows ayarları, eski değerleriyle tek listede. Tek tek ya da hepsini birden geri alabilirsin. Kaldırma programı da artık bunu soruyor; uygulamayı kaldırınca ayarları geride kalmıyor.
- **Daha dürüst tarama**: tamamlanamayan kontroller ya da kapalı antivirüs artık "Temiz" sonucu vermiyor. Ağ bağlantıları ve çekirdek sürücüleri ayrı birer toplayıcı oldu (toplam 20), toplayıcılar aynı anda çalışıyor ve süresi dolan toplayıcı bulduklarını koruyor.
- **Daha az yanlış alarm**: program güncellemeleri ve silinen programlar onlarca uyarı yerine tek bildirim oluyor, güvenilen klasörler ve yayıncılar tam eşleşmeyle aranıyor, Bun ile yapılmış programlar kendi geçici dosyaları yüzünden bildirilmiyor.
- **Daha güvenli araçlar**: çift dosya bulucu kendiliğinden hiçbir şey seçmiyor, sakladığı kopyayı yeniden kontrol ediyor, uygulama ve oyun klasörlerine dokunmuyor. Geri alması zor işlemler önce soruyor. Uzun onarımlar iptal edilebiliyor, düğmeler aynı işi iki kez başlatamıyor.
- **Arka planda daha sessiz**: çubuk ve gösterge daha az işlemci kullanıyor, otomatik RAM temizliği kullandığın programa dokunmuyor, ekran kartı fanı çökmeden sonra otomatiğe dönüyor.
- **Dürüst ayarlar**: yararı kanıtlanmamış üç ayar hazır profillerden çıktı ve açıklamaları bunu söylüyor. Discord, OBS ve Steam, Oyun Modu'nda yavaşlatılmıyor.
- **Paylaşılabilir raporlar**: HTML raporu adlar ve yollar gizlenerek kaydedilebiliyor; komut satırına `--export-html`, `--export-md` ve `--save-baseline` eklendi.
- **Her yerde Türkçe**: tarama bulguları, araç sonuçları ve kurulum programı da artık Türkçe.
- **Klavye ve ekran okuyucuyla daha kolay**: üzerinde olduğun düğme artık görünür bir çerçeveyle belli oluyor; her düğmenin, alanın ve tablonun bir adı var.
- **Sade görünüm**: menünün altındaki kutuyu işaretleyince uzmanlara yönelik sekmeler gizleniyor. Hiçbir şey kapanmıyor; Ctrl+K ile her sayfa yine açılıyor.
- **Daha derli toplu sayfalar**: boş tablolar ve onlara ait düğmeler sonuç gelene kadar gizleniyor, uzun yollar "…" ile bitip üzerine gelince tam görünüyor, sarı renk yalnızca dikkat isteyen yerde çıkıyor.
- **Başkalarına daha az yetki**: web sayfaları ve yalnızca senin hesabına kurulu programların kaldırıcıları artık bu uygulamanın yönetici yetkisiyle değil, senin kendi yetkinle açılıyor. winget çalıştırılmadan önce dosyasının gerçekten Microsoft'a ait olduğu denetleniyor.
- **Uygulama güncellemeleri ne olduğunu söylüyor**: sıradaki uygulamayı ve güncellenemeyenlerin nedenini anlaşılır sözlerle görüyorsun. Başarısız bir denetim artık "0 güncelleme" gibi görünmüyor.
- **"Dosyayı Doğrula" imzayı gerçekten denetliyor**: imzalandıktan sonra değiştirilmiş bir program eskiden imzalı görünüyordu. Büyük dosyalar, USB taraması ve temizlik önizlemesi artık pencereyi dondurmuyor.
- **Gerçekte ne varsa onu gösteren listeler**: zamanlanmış görevler bazı bilgisayarlarda boş kalıyor, DNS sayfası var olmayan bir düzine bağdaştırıcı sunuyordu. Türkçe harfli adlar, tarayıcı uzantıları ve temizlik hedefleri artık okunuyor.
- **Anlamı olan oyun ping'i**: "Valve" adresi herkes için Seul'deydi. Test artık sana en yakın beş Counter-Strike 2 bölgesini buluyor. Windows Update bekleyen sürücüleri de listeliyor ve 90 GB'lık indirme göstermiyor.
- **Güvenebileceğin artık klasör listesi**: hâlâ kullandığın mağaza uygulamalarının, Steam oyunlarının ve taşınabilir programların klasörleri artık sayılıyordu. Şimdi yalnızca sahibi olmayan ve 90 gündür değişmeyen klasörler çıkıyor.
- **Bilgisayarım oyunlarıma hazır mı?** Hile koruması sayfası Valorant, FACEIT, Battlefield 6, Call of Duty ve diğerleri için neyin eksik olduğunu açıkça söylüyor; Bellek Bütünlüğü'nü artık herkese zorunlu göstermiyor. DMA koruması ve ekran kartı belleği doğru okunuyor.
- **Windows'un kendisi için alarm yok**: her Windows'ta bulunan bir WMI kaydı şüpheli gösteriliyor ve silinebiliyordu. Artık tanınıyor ve korunuyor. Çökme listesi hangi programın çöktüğünü yazıyor.
- **Defender kapalıysa açıkça söyleniyor**: Defender'ın kapatıldığı bilgisayarlarda tarama yalnızca "kontrol tamamlanamadı" diyordu. Artık antivirüs korumasının kapalı olduğunu söylüyor.
- **Tablolar doğru sıralanıyor**: "Boyut" başlığına tıklayınca artık 2 GB, 900 KB'ın üstünde. Süreler, tarihler ve sürümler de değerine göre sıralanıyor; yenilenen tablo seçtiğin sırayı koruyor.
- **Küçük pencereler**: Tarama Geçmişi'nin başlığı, fan eğrisinin açıklaması ve tabloların son sütunu artık ezilmiyor.
- **Kod yerine kelime**: "HighPerformance", "True" ve "Microsoft Windows NT 10.0" yerine "Yüksek performans", "Evet" ve "Windows 11 Pro 26H2". Boyutlar Türkçede virgülle yazılıyor.
- **"İnceleme gerekli" artık neyi olduğunu gösteriyor**: ana sayfa bir şeyi kontrol etmeni isterken Bulgular boş kalabiliyor, üst çubuk da "Temiz" diyebiliyordu. İpuçları artık Bulgular'da listeleniyor ve üçü de aynı şeyi söylüyor.
- **Dil değişince her şey değişiyor**: açık listeler, imza kılavuzu ve dosya türü listesi eski dilde kalıyordu.
- **Arama, gördüğünü buluyor**: Ctrl+K artık bütün sayfaları listeliyor ve başka adlarıyla da buluyor ("valorant", "firewall"). Türkçe harfler fark etmiyor, aramalar ekranda yazan Türkçe kelimelere ve dosya yollarına da bakıyor, program kaldırıcıda arama kutusu var.
- **İzin listesi hemen etkili**: izin verdiğin bulgu bir sonraki taramayı beklemeden listeden çıkıyor, kuralı kaldırınca geri geliyor.
- **Site engelleme**: HOSTS tablosuna artık satır eklenip silinebiliyor. Windows'un kendi örnek satırları kapalı kural gibi görünmüyor ve dil değiştirmek kaydetmediğin satırları silmiyor.
- **Sonuç yazıları dile uyuyor**: bir aracın sayfaya yazdığı sonuç da dil düğmesiyle birlikte değişiyor; tablolarının satırları ve ondalık virgülü de öyle.
- **Daha az not, daha açık sayı**: geçici klasördeki programlar, silinen program dosyaları ve benzeri olağan izler dosya başına değil, tür başına tek notta gösteriliyor; ana sayfa da her notu değil, kontrol edilmesi gerekenleri sayıyor.
- **"İmzasız" artık kontrol edilmiş demek**: imza bilgisi olmayan her şeye, Steam'e ya da bir USB aygıtına bile "İmzasız" deniyordu. Tarama artık geçmiş listelerindeki programların imzasını, dosya hâlâ yerindeyse okuyor; geri kalanı "Kontrol edilmedi" diyor. Bir deneme bilgisayarında 432 "imzasız" kayıt 35'e indi.
- **Rozetli sütunlar sıralanabiliyor**: Seviye, Durum ve Sınıflandırma başlıklarına tıklamak artık işe yarıyor; seviye harfe göre değil önemine göre sıralanır. Ekran okuyucular tablo satırını program kodu olarak değil hücreleriyle okuyor.
- **Korumalı Windows işlemleri doğru okunuyor**: csrss, lsass, antivirüs ve anti-cheat işlemleri, dosyaları okunamadığı için "İmzasız" görünüyordu. Uygulama dosya adını artık Windows'un izin verdiği yoldan okuyor, gerçekten okuyamazsa "Okunamadı" diyor. Sistem dosyası taklidi yapan korumalı programlar da artık bulunuyor.
- **Disk testi gerçekten diski ölçüyor**: okuma hızı Windows'un bellek önbelleğinden geliyor ve olduğundan kat kat yüksek çıkabiliyordu. Artık önbellek atlanıyor ve test daha büyük (256 MB).
- **Hata kaydı elinin altında**: bir şey ters gittiyse güncelleme penceresinde hata kaydını gösteren bir düğme var. Bir araçtaki hata artık süren taramayı bitmiş gibi göstermiyor.
- **Güvenlik**: değiştirilmiş karantina kayıtları ve ayar yedekleri artık uygulamaya Windows klasörüne dosya yazdıramıyor, başka bir dosyayı sildiremiyor ve ilgisiz kayıt defteri değerlerini değiştirtemiyor. Windows klasöründen karantinaya alınmış bir dosya masaüstüne geri veriliyor.

## [v1.2.0] - 2026-12-25

### English
- **Hidden screens are back**: Scanned Items, 3rd-Party Software, USB & External Drives, Deep Inspect, Signature Guide, Startup Manager, Deep PC Tweaks, Scan History and Appx/scheduled task removal could not be opened since the v1.1 redesign. Each now has its own tab and a Ctrl+K entry.
- **Safer cleaning**: the leftover finder matched on the first word of a name, so choosing "Google Drive" could list the whole Chrome profile. It now needs an exact match, shows full paths and asks before moving anything. Items that would not fit in the Recycle Bin, or sit on a drive without one, are left alone.
- **Undo works as promised**: DNS returns to your own servers instead of always DHCP, Game Mode gives back your power plan even after a crash, power tweaks revert on the plan they changed, and a damaged quarantine list is recovered from a backup. Saving HOSTS keeps your comments.
- **Turkish Windows**: blocked apps now show in the firewall list and can be unblocked, and winget updates are found.
- **Correct numbers**: ping, DNS and update sizes were shown wrongly (23 ms as 231 ms). Live CPU, RAM and GPU values no longer freeze after returning from the tray or a rescan.
- **Fewer false alarms**: ordinary unsigned graphics programs are no longer reported as critical.
- **Updates**: only releases from this project's own repository are accepted, and the installer is locked between verification and launch.
- **Also fixed**: the dock opening from other monitors and on scaled displays, a cancelled rescan leaving a stuck window, the window freezing during Deep Clean, errors in the tray closing the app, missing temperature alerts in the tray, and mixed English and Turkish texts.

### Türkçe
- **Kaybolan ekranlar geri geldi**: Taranan Öğeler, 3. Parti Yazılımlar, USB & Harici Sürücüler, Derin İnceleme, İmza Kılavuzu, Başlangıç Yöneticisi, Derin PC Ayarları, Tarama Geçmişi ve Appx/zamanlanmış görev kaldırma v1.1 tasarımından beri açılamıyordu. Artık her birinin kendi sekmesi ve Ctrl+K kaydı var.
- **Daha güvenli temizlik**: artık bulucu, adın ilk kelimesiyle eşleştirdiği için "Google Drive" seçilince bütün Chrome profilini listeleyebiliyordu. Artık tam eşleşme arıyor, tam yolları gösteriyor ve taşımadan önce soruyor. Geri Dönüşüm Kutusu'na sığmayan ya da kutusu olmayan sürücüdeki öğelere dokunmuyor.
- **Geri alma söz verdiği gibi çalışıyor**: DNS her zaman DHCP'ye değil kendi sunucularına dönüyor, Oyun Modu çökmeden sonra bile güç planını geri veriyor, güç ayarları değiştirildikleri planda geri alınıyor, hasar gören karantina listesi yedekten kurtarılıyor. HOSTS kaydedilirken yorumların korunuyor.
- **Türkçe Windows**: engellenen uygulamalar güvenlik duvarı listesinde görünüyor ve engeli kaldırılabiliyor, winget güncellemeleri bulunuyor.
- **Doğru sayılar**: ping, DNS ve güncelleme boyutları yanlış gösteriliyordu (23 ms yerine 231 ms). Canlı CPU, RAM ve GPU değerleri tepsiden dönünce ya da yeniden taramadan sonra donmuyor.
- **Daha az yanlış alarm**: sıradan imzasız grafik programları artık kritik olarak bildirilmiyor.
- **Güncellemeler**: yalnızca bu projenin kendi deposundaki sürümler kabul ediliyor, kurulum dosyası doğrulama ile başlatma arasında kilitleniyor.
- **Ayrıca düzeltildi**: çubuğun başka monitörlerden ve ölçekli ekranlarda yanlış açılması, iptal edilen taramanın pencereyi takılı bırakması, Derin Temizlik sırasında donma, tepsideki hataların uygulamayı kapatması, tepsideyken gelmeyen sıcaklık uyarısı ve karışık Türkçe-İngilizce metinler.

## [v1.1.7] - Hotfix

### English
- **New Brand Logo & Identity (`Fosheptic PC Manager`)**: Replaced `brand-f.png`, `brand-f.ico` (7 Windows sizes), and `brand-intro.png` with the new chrome F-sliders emblem and updated user-facing application titles, system tray labels, and installer display name to **Fosheptic PC Manager**.

### Türkçe
- **Yeni Uygulama Logosu ve İsim (`Fosheptic PC Manager`)**: `brand-f.png`, `brand-f.ico` (7 Windows boyutu) ve `brand-intro.png` yeni krom F amblemiyle yenilendi; pencere başlıkları, sistem tepsisi ve kurulum görünen adı **Fosheptic PC Manager** olarak güncellendi.

## [v1.1.6] - Hotfix

### English
- **Unclipped Visuals & Gauge Glow**: Expanded the Home risk score ring container to an unclipped `112x112` canvas so the circular arc and radial glow never clip into a square box; removed square corner bleed on `StudioView`, enabled dynamic-width sparklines in Live Health, and inset the top-notch rim stroke by `0.5` DIP.
- **1:1 Windows Task Manager Telemetry Parity**: Switched CPU telemetry to Windows Task Manager's `\Processor Information(_Total)\% Processor Utility` counter (with boost-clock-scaled fallback), matched RAM % directly to `GlobalMemoryStatusEx.dwMemoryLoad`, and replaced the bounded per-PID GPU query with a persistent `PdhGetFormattedCounterArrayW` wildcard query across all primary WDDM engines.
- **Simultaneous Multi-View Lockstep Sync**: Subscribed Home, Live Health, Fan Control, Mini HUD, and the Top Desktop Bar directly to `SystemHealthMonitor.LiveSampleUpdated` (`1s` cadence with `450ms` initial prime and coalesced `_refreshPending` updates) using shared integer formatting so all surfaces match Windows Task Manager simultaneously.

### Türkçe
- **Kırpılmayan Görünüm & Halka Parıltısı**: Ana Sayfa risk skoru halkası kırpılmayan `112x112` tuvale taşındı; pencere köşe taşmaları giderildi, Canlı Sağlık sparkline grafikleri dinamik genişliğe geçirildi ve üst çubuk kenar çizgisi `0.5` DIP içeri alınarak kırpılma kaldırıldı.
- **Görev Yöneticisi ile 1:1 Birebir Telemetri**: CPU ölçümü Windows Görev Yöneticisi'nin `\Processor Information(_Total)\% Processor Utility` sayacına geçirildi, RAM yüzdesi doğrudan `dwMemoryLoad` ile eşitlendi ve GPU kullanımı kalıcı `PdhGetFormattedCounterArrayW` WDDM motor dizisi sorgusuyla birebir hizalandı.
- **Tüm Ekranlarda Eşzamanlı Senkronizasyon**: Ana Sayfa, Canlı Sağlık, Fan Kontrolü, Mini HUD ve Üst Masaüstü Çubuğu ortak `1sn` `LiveSampleUpdated` akışına ve ortak tam sayı biçimlendiricilerine bağlanarak tüm değerlerin aynı anda güncellenmesi sağlandı.

## [v1.1.5] - Hotfix

### English
- **Bezel-Fused Concave Top Notch Bar**: Replaced the detached floating pill with a monitor-integrated concave-shoulder top notch (flush top edge, continuous acrylic glass blur + vertical rim gradient, zero-pixel auto-hide when away, smooth VSync extrusion animation).
- **1-to-1 Attached App Views**: Clicking any tab in the top bar now opens the full real Fosheptic view directly attached below the bar with top-bar on/off toggles in the title bar, Home, and system tray.
- **Balanced Simplified Home**: Redesigned the Home screen into a clean 3-row Bento layout (1-Click Boost & Security Score, 4 Feature Cards, Live System Pulse & Quick Controls) eliminating empty bottom space.

### Türkçe
- **Monitöre Bitişik İçbükey Üst Çubuk (Notch)**: Havada asılı duran kapsül yerine monitör çerçevesiyle birleşik içbükey omuzlu üst çubuk (üst kenar sıfır boşluk, gerçek zamanlı cam bulanıklığı + dikey çerçeve gradyanı, uzaklaşınca sıfır piksel gizlenme, akıcı VSync açılış/kapanış animasyonu).
- **Birebir Bağlı Uygulama Görünümleri**: Üst çubuktaki herhangi bir sekmeye tıklandığında ilgili gerçek Fosheptic ekranı doğrudan çubuğun altında açılır; başlık çubuğu, Ana Sayfa ve sistem tepsisinde üst çubuk Aç/Kapat anahtarı eklendi.
- **Dengeli ve Sade Ana Sayfa**: Alt kısımdaki boşluğu kaldıran 3 satırlı dengeli Bento düzeni (Tek Tıkla Hızlandırma & Güvenlik Skoru, 4 Özellik Kartı, Canlı Sistem Nabzı ve Hızlı Kontroller).

## [v1.1.4] - Hotfix

**EN**
• Hotfix: Eliminated the black-box acrylic backdrop artifact on the Desktop Command Dock (`CommandDockWindow`) by hiding the window completely (`Hide()`, zero pixels & zero CPU) until the cursor touches the screen edge, then sliding the acrylic window smoothly from the monitor bezel (`y = -h → 0`).
• Hotfix: Aligned the frosted flyout drawer cleanly with the dock width (`HorizontalAlignment="Stretch"`) and preserved the translucent `TintOpacity 0.15` acrylic glass + metallic border aesthetic with zero gap at the top screen edge.

**TR**
• Hotfix: Masaüstü Çubuğu'ndaki (`CommandDockWindow`) siyah kutu sorunu giderildi; fare ekranın en üst kenarına götürülmedikçe pencere tamamen gizli (`Hide()`, 0 piksel ve 0 CPU) kalır, kenara değildiğinde akrilik cam çubuk doğrudan üst kenardan (`y = -h → 0`) sıfır boşlukla kayarak açılır.
• Hotfix: Alt çekmece (`DockFlyoutBorder`) çubuk genişliğine tam hizalandı ve `TintOpacity 0.15` yarı saydam akrilik cam + metalik kenarlık tasarımı korundu.

## [v1.1.3] - Hotfix

**EN**
• Hotfix: Redesigned the Desktop Command Dock (`CommandDockWindow`) as a flush-attached zero-gap edge drawer that stays cleanly tucked at the screen edge and slides out smoothly on hover, with native translucent acrylic blur-behind and adaptive rounded corners.
• Hotfix: Added a `500ms` focus-transition guard and flyout fullscreen lock so clicking dock tabs while in a game or borderless window no longer bounces focus or closes the drawer.
• Hotfix: Added automatic app relaunch after silent updates (`skipifnotsilent` + `/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS`), enabled startup update checks by default, and added prominent `"New Update"` badges across the top bar, sidebar, and dock.

**TR**
• Hotfix: Masaüstü Çubuğu (`CommandDockWindow`) ekran kenarına sıfır boşlukla birleşik gömülü duran, fare kenara götürüldüğünde pürüzsüz animasyonla açılan, gerçek yarı saydam akrilik bulanıklaştırmalı yeni tasarımla güncellendi.
• Hotfix: Oyundayken veya çerçevesiz pencerede dok sekmelerine tıklandığında odağın oyuna kaçıp çekmecenin kapanmasını önleyen `500ms` odak koruması eklendi.
• Hotfix: Sessiz güncellemelerden sonra uygulamanın otomatik yeniden açılması (`skipifnotsilent`), açılışta otomatik güncelleme kontrolü ve üst bar, sol menü ile masaüstü çubuğunda belirgin `"Yeni Güncelleme"` bildirimi eklendi.

## [v1.1.2] - Hotfix

**EN**
• Hotfix: Added embedded interactive 6-tab frosted-glass flyout panels directly inside the Desktop Command Dock (`Home`, `Security`, `Clean`, `Updates`, `System & Fan`, `Theme`) so every section opens right at the dock without launching the full window.
• Hotfix: Switched Live Health telemetry to Windows Task Manager's exact kernel/PDH sources (`ntdll.dll` `NtQuerySystemInformation(8)` for CPU %, `GlobalMemoryStatusEx` `Total - Available` for RAM %, and filtered 2048-engine WDDM counters for GPU %).
• Hotfix: Fixed Windows boot auto-start reliability (`LogonTrigger` without `UserId`, default-checked Inno Setup Task Scheduler task, and `settings.json` sync) and cleaned the S.M.A.R.T. status note.

**TR**
• Hotfix: Masaüstü Çubuğu'na (`CommandDockWindow`) 6 ana sekmenin (`Ana Sayfa`, `Güvenlik`, `Temizlik`, `Güncelle`, `Sistem & Fan`, `Tema`) doğrudan çubuk altında açılan interaktif buzlu cam çekmece panelleri eklendi.
• Hotfix: Canlı Sağlık verileri doğrudan Görev Yöneticisi'nin çekirdek/PDH kaynaklarına geçirildi (CPU % için `ntdll.dll` `NtQuerySystemInformation(8)`, RAM % için `Total - Available` ve GPU % için 2048 motorlu filtrelenmiş WDDM sayaçları).
• Hotfix: Windows açılışta otomatik başlatma (`UserId` kısıtı kaldırılmış `LogonTrigger`, kurulumda varsayılan işaretli görev kaydı ve `settings.json` senkronizasyonu) düzeltildi; S.M.A.R.T. durum notu temizlendi.

## [v1.1.1] - Hotfix

**EN**
• Hotfix: Redesigned the Desktop Command Dock (`CommandDockWindow`) with a frosted-glass metallic border (`CornerRadius 10`, metallic gradient border, vector icons) and direct 1-click access to all 6 app tabs (`Home`, `Security`, `Clean`, `Updates`, `System`, `Theme`).
• Hotfix: Eliminated desktop dock show/hide lag and stutter by removing software-rendered `DropShadowEffect`, moving taskbar/fullscreen detection off the UI thread (`350ms`), and adding a smooth `150ms` `CubicEase` fade & slide animation.

**TR**
• Hotfix: Masaüstü Çubuğu (`CommandDockWindow`) buzlu cam & metalik kenarlık (`CornerRadius 10`, vektör ikonlar) ile yenilendi ve uygulamanın 6 ana sekmesine (`Ana Sayfa`, `Güvenlik`, `Temizlik`, `Güncelle`, `Sistem`, `Tema`) doğrudan tek tıkla erişim eklendi.
• Hotfix: Yazılım tabanlı `DropShadowEffect` kaldırılarak, görev çubuğu/tam ekran kontrolü UI thread dışına (`350ms`) alınarak ve `150ms` `CubicEase` yumuşak açılış animasyonu eklenerek masaüstünde belirme gecikmesi ve donma giderildi.

## [v1.1.0] - 2026-12-11

**EN**
• Added Floating Desktop Command Dock (`CommandDockWindow`) that automatically docks opposite the Windows taskbar (Top/Bottom/Left/Right), auto-hides during fullscreen apps/games, inherits Theme Studio colors live, and provides 1-click RAM clean, protected Cache clean, Fan mode toggle, Quick Scan, and Mini HUD controls.
• Upgraded Windows Boot Auto-Start to native `Schedule.Service` COM API (`TryQueryTaskViaCom` / `TryCreateTaskViaCom` / `TryDeleteTaskViaCom`) with `schtasks.exe` fallback and live status summary.
• Added embedded Visual HSV Color Picker (2D Saturation/Value pad, Rainbow Hue bar, 6 clickable slot selectors, and 18 quick swatches) in Theme Studio, and eliminated 8-bit ambient glow banding with a 256×256 dithered `WriteableBitmap` `ImageBrush`.
• Fixed Task Manager CPU % parity (`GetSystemTimes` 1s delta + `% Processor Time` instead of boost-inflated `% Processor Utility`), eliminated 8-second GPU NVML spikes via `ResolveGpuUtilization`, and fixed Live Health GPU card header text overlap.

**TR**
• Windows görev çubuğunun tam karşısında otomatik konumlanan (Üst/Alt/Sol/Sağ), tam ekran oyun/videoda otomatik gizlenen, Tema Stüdyosu renklerini canlı alan ve tek tıkla RAM/Cache temizliği, Fan modu, Hızlı Tarama ve Mini HUD sunan Yüzen Masaüstü Çubuğu (`CommandDockWindow`) eklendi.
• Windows açılışta otomatik başlatma native `Schedule.Service` COM API (`TryQueryTaskViaCom` / `TryCreateTaskViaCom` / `TryDeleteTaskViaCom`) + `schtasks.exe` yedeği ile güçlendirildi.
• Tema Stüdyosu'na gömülü Görsel HSV Renk Seçici (2D Doygunluk/Parlaklık alanı, Gökkuşağı Ton çubuğu, 6 hedef alan ve 18 hazır renk) eklendi; 256×256 dithered `WriteableBitmap` (`ImageBrush`) ile arka plan halkalanması (banding) giderildi.
• CPU % Görev Yöneticisi ile eşitlendi (`GetSystemTimes` + `% Processor Time`), WDDM GPU yenilemesindeki 8 saniyelik NVML sıçraması giderildi (`ResolveGpuUtilization`) ve GPU kart başlığındaki yazı çakışması düzeltildi.

## [v1.0.9]

**EN**
• Added Custom Theme Studio in its own bottom-left sidebar tab with 7 curated presets, live hex + ColorDialog pickers, WCAG contrast buttons, glass/glow sliders, and JSON import/export.
• Fixed Live Health 1000ms telemetry jitter by removing slow WMI queries from the fast-path sampler, matching Windows Task Manager GPU % via WDDM `\GPU Engine(*)\Utilization Percentage`, and offloading slow disk/thermal caches off the UI thread.
• Added direct NVMe/SSD temperature reading via Win32 `IOCTL_STORAGE_QUERY_PROPERTY` and fixed header text overlap on the Live Health GPU/Disk cards.

**TR**
• Sol alt kenar çubuğuna 7 hazır tema, canlı Hex + Windows renk seçici, otomatik kontrast, cam/parıltı kaydırıcıları ve JSON içe/dışa aktarma destekli Özel Tema Stüdyosu eklendi.
• Canlı Sağlık 1sn döngüsünden yavaş WMI çağrısı çıkarılarak takılma giderildi, GPU % ölçümü WDDM (`\GPU Engine(*)\Utilization Percentage`) ile Görev Yöneticisi'ne eşitlendi ve ağır önbellek sorguları UI thread dışına taşındı.
• Win32 `IOCTL_STORAGE_QUERY_PROPERTY` ile doğrudan NVMe/SSD sıcaklık okuması eklendi ve GPU/Disk kart başlıklarındaki yazı çakışması düzeltildi.

## [v1.0.8]

**EN**
• Synchronized CPU (`GetSystemTimes` 1000ms delta) & RAM (`Total - Avail - Modified`) across Overview, Live Health, and Mini HUD to match Windows Task Manager.
• Added MSI Afterburner-style GPU Fan Control via signed `nvml.dll` (`Auto VBIOS`, `Manual %`, draggable 5-point `Custom Curve`, saved profile startup option, and safe restore-to-Auto on exit).
• Added Single-Instance Guard (`Mutex` + `EventWaitHandle` tray wakeup), dark System Tray quick HUD/Fan menu & live tooltip, and Mini HUD GPU Fan % display.
• Hardened Task Scheduler logon auto-start (`<Delay>PT5S</Delay>` + CLI fallback), pinned all assembly P/Invokes to `System32` + hardened `winget`/`msiexec`, and added persistent Game/Shader & App Cache Protection exclusions across all cleaners.

**TR**
• CPU (`GetSystemTimes` 1000ms delta) ve RAM (`Total - Avail - Modified`) ölçümleri Ana Sayfa, Canlı Sağlık ve Mini HUD genelinde Windows Görev Yöneticisi ile birebir senkronize edildi.
• Resmi imzalı `nvml.dll` üzerinden MSI Afterburner tarzı GPU Fan Kontrolü (`Otomatik VBIOS`, `Manuel %`, fareyle sürüklenebilir 5 noktalı `Özel Eğri`, açılış profili ve çıkışta otomatik VBIOS'a dönüş) eklendi.
• Tek-örnek koruması (tepsiden uyandırma), koyu Sistem Tepsisi HUD/Fan hızlı menüsü, canlı tepsi özeti ve Mini HUD GPU Fan % göstergesi eklendi.
• Açılışta otomatik başlatma (`PT5S` gecikme + CLI yedeği), assembly düzeyinde `System32` DLL sabitlemesi + `winget`/`msiexec` sertleştirmesi ve tüm temizleyicilerde kalıcı Oyun/Shader & Program Önbellek Koruması eklendi.

## [v1.0.7]

**EN**
• Added a persistent `Updates` button directly in the top command bar for instant access from any screen.
• Eliminated chronic CPU/Disk telemetry desync and refresh-click jitter by serializing live sampling (`950ms` rate-limit gate), syncing primary CPU % with Windows Task Manager (`GetSystemTimes`), and using `\PhysicalDisk(_Total)\% Idle Time`.

**TR**
• Her ekrandan tek tıkla erişilebilmesi için üst komut çubuğuna doğrudan `Güncellemeler` butonu eklendi.
• Örnekleme kapısı (`950ms` hız sınırı + seri kilit), Windows Görev Yöneticisi ile uyumlu birincil `GetSystemTimes` CPU % ölçümü ve `\PhysicalDisk(_Total)\% Idle Time` ile kronik senkronizasyon ve anlık yenileme bozulmaları kalıcı olarak giderildi.

## [v1.0.6]

**EN**
• Fixed CPU % sampling to match Task Manager (`% Processor Utility` / `GetSystemTimes`) and enriched Disk & Thermal card with real Disk R/W MB/s + NVMe temperature.
• Fixed live Camera/Mic active detection via `ConsentStore` + WASAPI audio capture sessions, deduplicated stale app version folders, and sorted active apps first.
• Upgraded Clean Trace / Log to genuinely wipe matching OS traces (Prefetch, BAM/DAM, MuiCache, UserAssist, Recent, and DPS memory cache).
• Redesigned Findings toolbar & filter chips into a sleek single-row dark layout, and upgraded Windows Auto-Start to an elevated Task Scheduler logon task (`--tray`).

**TR**
• İşlemci % ölçümü Görev Yöneticisi ile eşitlendi (`% Processor Utility` / `GetSystemTimes`) ve Disk & Sıcaklık kartına gerçek Disk Okuma/Yazma MB/s ile NVMe sıcaklığı eklendi.
• Kamera/Mikrofon aktiflik tespiti `ConsentStore` + canlı WASAPI yakalama oturumlarıyla düzeltildi, eski sürüm klasörleri tekilleştirildi ve aktif uygulamalar en üste taşındı.
• İzi / Logu Temizle işlemi Prefetch, BAM/DAM, MuiCache, UserAssist, Recent ve DPS bellek önbelleğini PC'den gerçekten temizleyecek şekilde yenilendi.
• Bulgular araç çubuğu ve filtre çipleri sade tek satırlı görünüme alındı; PC açılışında otomatik başlatma yönetici yetkili Task Scheduler görevi (`--tray`) ile düzeltildi.

## [v1.0.5]

**EN**
• Redesigned Mini HUD into a sleek top-right click-through overlay (`Ctrl+Shift+H`).
• Simplified all sections and inner tabs into a cleaner, easier-to-use layout.
• Added Driver Update Checker (official vendor links) and 1-Click Windows Update Hub.
• Fixed clipped letters on buttons/tables, added Select All + batch app updates, and lowered idle CPU/RAM usage.

**TR**
• Mini HUD, sağ üstte tıklamaları arkaya geçiren şık oyun overlay tasarımına yenilendi (`Ctrl+Shift+H`).
• Ana menü ve iç sekmeler çok daha sade, anlaşılır ve kullanıcı dostu hale getirildi.
• Güncel olmayan sürücü denetimi (resmi üretici sayfaları) ve 1-Tık Windows Güncelleme eklendi.
• Buton/tablolardaki yarım harf sorunları düzeltildi, Tümünü Seç + toplu uygulama güncelleme eklendi ve boşta CPU/RAM kullanımı düşürüldü.

## [v1.0.4]

**EN**
• Added 1-Click Smart Care audit & fix on the Overview dashboard.
• Added Windows Update Remnants cleaner and 4-step System Corruption Repair (DISM, SFC, CHKDSK).
• Added Pro Guard & Tools tab: Startup & Hosts Guard, 1-Click Firewall Blocker, Camera/Mic Monitor, Browser Extension Auditor, Privacy Shield, USB Shield, Revo-style Uninstaller & Leftover Cleaner, File Unlocker, Winget Updater, Game Server Ping, LAN Scanner, Boot Analyzer, Disk Speed Benchmark, Pre-Format Backup, and Thermal Alerts.
• Added `Ctrl+K` Command Palette and optional Mini Floating Desktop HUD.

**TR**
• Genel Bakış ekranına 1-Tık Akıllı Bakım denetimi ve onarımı eklendi.
• Windows Update kalıntı temizleyici ve 4 adımlı Sistem Bozulma Onarımı (DISM, SFC, CHKDSK) eklendi.
• Pro Guard & Araçlar sekmesi eklendi: Başlangıç & HOSTS Koruması, 1-Tık Güvenlik Duvarı Engelleyici, Kamera/Mikrofon İzleyici, Tarayıcı Eklenti Denetimi, Gizlilik Kalkanı, USB Kalkanı, Revo Tipi Kaldırıcı & Artık Temizleyici, Dosya Kilit Açıcı, Winget Güncelleyici, Oyun Sunucusu Ping Testi, LAN Tarayıcı, Açılış Analizi, Disk Hız Testi, Format Öncesi Yedek ve Sıcaklık Uyarıları.
• `Ctrl+K` Komut Paleti ve isteğe bağlı Mini Masaüstü HUD penceresi eklendi.

## [v1.0.3]

**EN**
• Fixed an issue where in-app updates could fail while downloading.

**TR**
• Uygulama içi güncelleme indirilirken oluşan bağlantı hatası düzeltildi.

## [v1.0.2]

**EN**
• Fixed overlapping buttons and text clipping across tabs.
• Added multi-select deletion from both Fosheptic logs and Windows traces.
• Fixed persistence scan crash and incorrect disk size numbers.
• Sped up duplicate file scanning and protected critical Windows packages.
• Added clear explanations and cleanup actions when comparing scans.

**TR**
• Sekmelerdeki iç içe geçen butonlar ve taşan yazılar düzeltildi.
• Hem Fosheptic kayıtlarından hem Windows izlerinden çoklu seçimle silme eklendi.
• Kalıcılık taramasındaki çökme ve hatalı disk GB değerleri düzeltildi.
• Çift dosya taraması hızlandırıldı ve kritik Windows paketleri korumaya alındı.
• Tarama karşılaştırmasına neden özeti ve temizleme butonları eklendi.

## [v1.0.1]

**EN**
• Polished dark monochrome liquid-glass interface with zero blue tints.
• Added option to auto-start Fosheptic minimized in the system tray with Windows.
• Fixed in-app updater button alignment.

**TR**
• Tüm mavi tonlar kaldırılarak sade siyah/beyaz cam arayüzü tamamlandı.
• Windows açılışında sistem tepsisinde otomatik başlatma seçeneği eklendi.
• Güncelleme penceresindeki buton dizilimi düzeltildi.
