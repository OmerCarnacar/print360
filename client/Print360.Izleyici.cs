// Print360 - RDP yazdirma cozumu
// SPDX-License-Identifier: GPL-3.0-or-later
//
// KUYRUK IZLEYICI: bir isin sonucu TEK YERDE kesinlesir.
//
// Eskiden is Windows'a verilir verilmez sunucuya "OK" (basildi) yollaniyordu. Yazici kapaliysa
// ya da is kuyrukta takildiysa panel "Basildi", istemci gunlugu "uyari" diyor, iki ekran
// birbirini tutmuyordu; ajan bu sirada kapanirsa sonuc hic ogrenilemiyordu.
//
// Simdi: is Windows'a verilince izlemeye alinir (diske de yazilir). Kuyruktan cikip Windows
// "basildi" sayinca OK, takilirsa ya da silinirse HATA kaydedilir. Yerel kayit, sunucu paneli,
// istemci penceresi, bildirim ve hata raporu hep bu tek sonucu gosterir.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

static partial class ClientAgent
{
    internal class Izlenen
    {
        public string Dosya, Yazici, Kaynak;
        public DateTime Baslangic, SonIlerleme;
        public int SayacOnce, SonSayac, SonSayfa;
        public bool Takildi;                 // HATA bildirildi; sonradan basilirsa OK ile duzeltilir
        public bool Goruldu, DurumaBakildi;
        public DateTime? Cikti;              // kuyrukta artik gorunmuyor
    }

    static readonly List<Izlenen> izlenenler = new List<Izlenen>();
    static readonly AutoResetEvent izlemeSinyali = new AutoResetEvent(false);
    static string IzlemeDosyasi { get { return Path.Combine(Path.GetDirectoryName(printedCsv), "izlenen.csv"); } }
    const int IZLEME_SAAT = 24;              // bundan eski is artik izlenmez
    const int SAYAC_BEKLEME_SN = 10;         // is kuyruktan ciktiktan sonra Windows sayacina taninan sure

    internal static void IzlemeyeAl(string dosya, string yazici, string kaynak, int sayacOnce, DateTime simdi)
    {
        lock (izlenenler)
        {
            izlenenler.Add(new Izlenen { Dosya = dosya, Yazici = yazici, Kaynak = kaynak ?? "", Baslangic = simdi, SonIlerleme = simdi,
                                         SayacOnce = sayacOnce, SonSayac = sayacOnce });
            IzlemeyiYaz();
        }
        izlemeSinyali.Set();
    }

    internal static List<Izlenen> IzlenenKopya() { lock (izlenenler) return izlenenler.ToList(); }

    static void IzlemeyiYaz()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var i in izlenenler)
                sb.Append(string.Join(",", new[] { i.Dosya, i.Yazici, i.Kaynak, i.Baslangic.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    i.SayacOnce.ToString(), i.Takildi ? "1" : "0" }.Select(a => "\"" + a.Replace("\"", "\"\"") + "\"").ToArray())).Append("\r\n");
            string gecici = IzlemeDosyasi + ".tmp";
            File.WriteAllText(gecici, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(IzlemeDosyasi)) File.Replace(gecici, IzlemeDosyasi, null);   // yarim dosya kalmaz
            else File.Move(gecici, IzlemeDosyasi);
        }
        catch (Exception ex) { Ayr("Izleme listesi yazilamadi: " + ex.Message); }
    }

    // Ajan baski sirasinda kapandiysa (guncelleme, oturum kapatma) izleme kaldigi yerden surer
    internal static void IzlemeyiYukle(DateTime simdi)
    {
        lock (izlenenler)
        {
            izlenenler.Clear();
            try
            {
                if (!File.Exists(IzlemeDosyasi)) return;
                foreach (var ln in File.ReadAllLines(IzlemeDosyasi, Encoding.UTF8))
                {
                    var a = CsvAyir(ln); DateTime t; int s;
                    if (a.Length < 6 || !DateTime.TryParseExact(a[3], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                    if (!int.TryParse(a[4], out s)) s = -1;
                    izlenenler.Add(new Izlenen { Dosya = a[0], Yazici = a[1], Kaynak = a[2], Baslangic = t, SonIlerleme = simdi,
                                                 SayacOnce = s, SonSayac = s, Takildi = a[5] == "1" });
                }
            }
            catch (Exception ex) { Log("Izleme listesi okunamadi: " + Ortak.HataDetayi(ex)); }
            if (izlenenler.Count > 0) Log("Onceki calismadan " + izlenenler.Count + " isin sonucu bekleniyor; izlemeye devam ediliyor");
        }
    }

    static void KuyrukIzlemeDongusu()
    {
        IzlemeyiYukle(DateTime.Now);
        while (true)
        {
            int bekle = Timeout.Infinite;
            try
            {
                var l = IzlenenKopya();
                if (l.Count > 0)
                {
                    IzlemeTuru(DateTime.Now);
                    bekle = l.Any(i => (DateTime.Now - i.Baslangic).TotalSeconds < 20) ? 700 : 5000;
                }
            }
            catch (Exception ex) { Log("Kuyruk izleme hatasi: " + Ortak.HataDetayi(ex)); bekle = 5000; }
            izlemeSinyali.WaitOne(bekle);
        }
    }

    // Bir tur: her yazicinin kuyrugu ve sayaci BIR KEZ okunur, o yazicinin isleri degerlendirilir
    internal static void IzlemeTuru(DateTime simdi)
    {
        var biten = new List<Izlenen>();
        bool degisti = false;
        foreach (var g in IzlenenKopya().GroupBy(i => i.Yazici, StringComparer.OrdinalIgnoreCase))
        {
            var kuyruk = WindowsKuyruguOku(g.Key);
            int sayac = SayacOku(g.Key);
            int sayfa = kuyruk == null ? 0 : kuyruk.Sum(k => { int n = 0; if (k.Length > 3) int.TryParse(k[3], out n); return n; });
            foreach (var i in g)
            {
                bool oncekiTakildi = i.Takildi;
                if (IsiDegerlendir(i, kuyruk, sayac, sayfa, simdi)) biten.Add(i);
                degisti |= oncekiTakildi != i.Takildi;
            }
        }
        if (biten.Count == 0 && !degisti) return;
        lock (izlenenler) { izlenenler.RemoveAll(i => biten.Contains(i)); IzlemeyiYaz(); }
    }

    // true: sonuc kesinlesti, izleme biter
    static bool IsiDegerlendir(Izlenen i, List<string[]> kuyruk, int sayac, int sayfa, DateTime simdi)
    {
        // Yazici calisiyorsa (baska is bitiyor ya da sayfa ilerliyor) bekleyen is TAKILMIS sayilmaz
        if (sayac != i.SonSayac || sayfa != i.SonSayfa) { i.SonIlerleme = simdi; i.SonSayac = sayac; i.SonSayfa = sayfa; }

        double yas = (simdi - i.Baslangic).TotalSeconds;
        if (kuyruk == null)
        {
            if (yas < 30) return false;
            return Kesinles(i, "OK", "Windows'a verildi; kuyruk okunamadigi icin yazicidan ciktigi DOGRULANAMADI");
        }

        // Sayac yalniz bu yazicida daha once CALISTIGI gorulduyse kanit sayilir (bazi suruculer saymaz)
        bool guvenilir = i.SayacOnce > 0 && sayac >= i.SayacOnce;
        var benim = KuyruktakiIs(kuyruk, i.Dosya);
        if (benim.Count > 0 && !BasilmisDurum(benim[0][1]))
        {
            i.Goruldu = true; i.Cikti = null;
            if (!i.DurumaBakildi && yas >= 5)
            {
                i.DurumaBakildi = true;
                string d = YaziciAnlikDurum(i.Yazici);
                if (d != null)
                {
                    Log("UYARI: CIKTI WINDOWS KUYRUGUNDA BEKLIYOR: " + i.Dosya + " -> '" + i.Yazici + "' | " + d);
                    Bildir("Çıktı bekliyor", GorunenBelgeAdi(i.Dosya) + "\r\nYazıcı: " + i.Yazici + "\r\n" + Tr(d), false);
                }
            }
            return TakilmaDenetimi(i, kuyruk, simdi);
        }
        if (guvenilir && sayac == i.SayacOnce)
        {
            if (i.Cikti == null) i.Cikti = simdi;
            if ((simdi - i.Cikti.Value).TotalSeconds < SAYAC_BEKLEME_SN) return false;
            // Yedek motor belgeyi baska adla vermis olabilir: kuyruk bosalmadan karar verme
            if (!i.Goruldu && kuyruk.Count > 0) return TakilmaDenetimi(i, kuyruk, simdi);
            return Kesinles(i, "HATA: is Windows kuyrugundan silinmis ya da iptal edilmis; Windows basildi saymadi", null);
        }
        return Kesinles(i, "OK", guvenilir ? "Windows kuyrugundan cikti, Windows 'basildi' saydi" : "Windows kuyrugundan cikti");
    }

    // "Yazdirilan belgeleri sakla" acik yazicida biten is kuyrukta "Printed/Retained" olarak kalir
    static bool BasilmisDurum(string durum)
    {
        return System.Text.RegularExpressions.Regex.IsMatch(durum ?? "", @"\b(printed|retained|complete)\b|yazd.r.ld.|sakland.",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    static bool TakilmaDenetimi(Izlenen i, List<string[]> kuyruk, DateTime simdi)
    {
        int sn = (int)(simdi - i.SonIlerleme).TotalSeconds;
        if (!i.Takildi && sn >= KUYRUK_IZLEME_SN)
        {
            i.Takildi = true;
            Log(KuyrukTakildiMesaji(i.Dosya, i.Yazici, kuyruk, (int)(simdi - i.Baslangic).TotalSeconds));
            RecordPrinted(i.Dosya, YerelEtiket(i.Yazici), "HATA: yazicidan cikmadi, Windows kuyrugunda takili"
                + (kuyruk.Count > 0 ? " (durum: " + kuyruk[0][1] + ")" : "") + "; yaziciyi ve baglantisini kontrol edin", i.Kaynak);
            Bildir("Çıktı yazıcıdan çıkmadı", GorunenBelgeAdi(i.Dosya) + "\r\nYazıcı: " + i.Yazici
                   + "\r\nİş Windows kuyruğunda takılı; yazıcı açık ve bağlı mı?", false);
        }
        if ((simdi - i.Baslangic).TotalHours < IZLEME_SAAT) return false;
        Log("Izleme birakildi (" + IZLEME_SAAT + " saat gecti): " + i.Dosya + " hala '" + i.Yazici + "' kuyrugunda");
        return true;
    }

    static bool Kesinles(Izlenen i, string durum, string aciklama)
    {
        string belge = GorunenBelgeAdi(i.Dosya);
        if (durum == "OK")
        {
            RecordPrinted(i.Dosya, YerelEtiket(i.Yazici), "OK", i.Kaynak);
            Adim(7, "BASILDI", belge + " -> " + i.Yazici, aciklama + "; sunucuya bildirildi" + (i.Takildi ? " (once takilmisti)" : ""));
            Bildir("Yazdırıldı", belge + "  →  " + i.Yazici, true);
            return true;
        }
        Log("UYARI: BASILMADI: '" + belge + "' -> '" + i.Yazici + "' | " + durum.Substring(5).Trim());
        if (!i.Takildi)   // takildi diye zaten bildirildiyse ayni is icin ikinci uyari verme
        {
            RecordPrinted(i.Dosya, YerelEtiket(i.Yazici), durum, i.Kaynak);
            Bildir("Yazdırılamadı", belge + "\r\nYazıcı: " + i.Yazici + "\r\nİş kuyruktan silinmiş ya da iptal edilmiş.", false);
        }
        return true;
    }
}
