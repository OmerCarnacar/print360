// Print360 - RDP yazdirma cozumu
// SPDX-License-Identifier: GPL-3.0-or-later
//
// ISTEMCI ARAYUZU: ortak gorunum (renk, yazi, dugme, kart, liste) ve durum penceresi.
// Olculer 96 dpi icindir; Tema.Uygula() pencereyi ekran olcegine (%125, %150...) buyutur.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

static partial class ClientAgent
{
    // ------------------------------------------------------------------ TEMA
    internal static class Tema
    {
        public static readonly Color Zemin = Color.FromArgb(0xF3, 0xF5, 0xF8), Kart = Color.White, Cizgi = Color.FromArgb(0xE1, 0xE5, 0xEB),
            Metin = Color.FromArgb(0x1B, 0x23, 0x30), Soluk = Color.FromArgb(0x5F, 0x6B, 0x7C), Vurgu = Color.FromArgb(0x25, 0x63, 0xEB),
            VurguAcik = Color.FromArgb(0xE3, 0xEC, 0xFD), Menu = Color.FromArgb(0x16, 0x1D, 0x2B), MenuSecili = Color.FromArgb(0x28, 0x34, 0x4A),
            Yesil = Color.FromArgb(0x15, 0x80, 0x3D), Kirmizi = Color.FromArgb(0xC2, 0x26, 0x26), Turuncu = Color.FromArgb(0xB4, 0x53, 0x09);

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        // Ilk pencereden ONCE cagrilmali: yoksa Windows pencereyi buyutup bulanik gosterir
        public static void Hazirla() { try { SetProcessDPIAware(); } catch { } }

        static float ekran;
        static float Ekran()
        {
            if (ekran == 0) try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) ekran = g.DpiX / 96f; } catch { ekran = 1; }
            return ekran;
        }

        public static float SinamaOlcegi;   // yalniz testler: baska bir ekran olcegini taklit eder
        public static float Olcek { get { return SinamaOlcegi > 0 ? SinamaOlcegi : Ekran(); } }
        public static int D(int px) { return (int)Math.Round(px * Olcek); }

        public static Font Yazi(float pt, FontStyle st = FontStyle.Regular, string ad = "Segoe UI") { return new Font(ad, pt * Olcek / Ekran(), st); }

        public static void Uygula(Form f)
        {
            f.AutoScaleMode = AutoScaleMode.None;
            if (Math.Abs(Olcek - 1) > 0.01f) f.Scale(new SizeF(Olcek, Olcek));
        }

        public static Color SeviyeRengi(string s)
        {
            return s == "iyi" ? Yesil : s == "hata" ? Kirmizi : s == "uyari" ? Turuncu : s == "bilgi" ? Vurgu : Soluk;
        }

        public static GraphicsPath Yuvarlak(Rectangle r, int yc)
        {
            var p = new GraphicsPath(); int c = yc * 2;
            p.AddArc(r.X, r.Y, c, c, 180, 90); p.AddArc(r.Right - c, r.Y, c, c, 270, 90);
            p.AddArc(r.Right - c, r.Bottom - c, c, c, 0, 90); p.AddArc(r.X, r.Bottom - c, c, c, 90, 90);
            p.CloseFigure(); return p;
        }

        static bool? simgeVar;
        public static bool SimgeVar   // Windows 10/11'in simge yazi tipi; yoksa simgesiz cizilir
        {
            get
            {
                if (simgeVar == null) try { using (var f = new FontFamily("Segoe MDL2 Assets")) simgeVar = true; } catch { simgeVar = false; }
                return simgeVar.Value;
            }
        }
    }

    // Gunluk ve nedenler ASCII yazilir (eski konsollar, sunucu eslestirmeleri); EKRANDA Turkce gosterilir.
    static readonly string[] trSozluk = ("acik:açık acin:açın adres:adres ag:ağ agi:ağı asiri:aşırı araniyor:aranıyor acilmamis:açılmamış baglanti:bağlantı baglantisi:bağlantısı "
        + "baglandi:bağlandı baglanilamadi:bağlanılamadı bagli:bağlı bekleniyor:bekleniyor belgeyi:belgeyi bulunamadi:bulunamadı bilgisayara:bilgisayara calismiyor:çalışmıyor "
        + "calisiyor:çalışıyor cevrimdisi:çevrimdışı cikis:çıkış cikmadi:çıkmadı cikti:çıktı degil:değil denendi:denendi duvari:duvarı durduruldu:durduruldu edilmis:edilmiş "
        + "erisim:erişim gorunmuyor:görünmüyor guvenlik:güvenlik hazir:hazır hazirlaniyor:hazırlanıyor hicbirinde:hiçbirinde icin:için icinde:içinde is:iş isi:işi iptal:iptal "
        + "kagit:kağıt kagidi:kağıdı kanali:kanalı kapagi:kapağı kapali:kapalı kullanilabilir:kullanılabilir kuyrugu:kuyruğu kuyrugunda:kuyruğunda kuyrugundan:kuyruğundan "
        + "mesgul:meşgul musteri:müşteri oturumu:oturumu otomatik:otomatik portu:portu saymadi:saymadı silinmis:silinmiş sikismasi:sıkışması sikisti:sıkıştı sunucularinin:sunucularının "
        + "suresi:süresi takili:takılı toner:toner ulasilamadi:ulaşılamadı ulasilamiyor:ulaşılamıyor uzak:uzak uzerinden:üzerinden yanit:yanıt yarim:yarım yavas:yavaş ya:ya "
        + "yazici:yazıcı yaziciyi:yazıcıyı baglantisini:bağlantısını yaziciya:yazıcıya yazicidan:yazıcıdan yazdirma:yazdırma yazdiriliyor:yazdırılıyor yazdiriyor:yazdırıyor isiniyor:ısınıyor zaman:zaman asimi:aşımı "
        + "dusuk:düşük basildi:basıldı bitti:bitti cok:çok engelliyor:engelliyor mudahalesi:müdahalesi gerekli:gerekli araniyor:aranıyor tum:tüm sunucuya:sunucuya acildi:açıldı "
        + "yonlendirmesi:yönlendirmesi dosya:dosya klasoru:klasörü").Split(' ');
    static Dictionary<string, string> trHarita;

    internal static string Tr(string s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        if (trHarita == null)
        {
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in trSozluk) { var a = c.Split(':'); if (a.Length == 2) m[a[0]] = a[1]; }
            trHarita = m;
        }
        var tr = new System.Globalization.CultureInfo("tr-TR");
        return System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\w.\\/:-])[A-Za-z]+(?![\w\\/]|\.\w)", e =>
        {
            string k = e.Value, y;
            if (!trHarita.TryGetValue(k.ToLowerInvariant(), out y)) return k;
            if (k.Length > 1 && k == k.ToUpperInvariant()) return y.ToUpper(tr);
            return char.IsUpper(k[0]) ? y.Substring(0, 1).ToUpper(tr) + y.Substring(1) : y;
        });
    }

    // ------------------------------------------------------------------ PARCALAR
    internal class Dugme : Button
    {
        readonly bool birincil;
        bool ustunde;

        public Dugme(string metin, bool birincil = false)
        {
            this.birincil = birincil;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Tema.Yazi(9f, birincil ? FontStyle.Bold : FontStyle.Regular);
            Text = metin; Cursor = Cursors.Hand; Height = 32; Margin = new Padding(0, 0, 8, 0);
            Width = (int)Math.Ceiling(TextRenderer.MeasureText(metin, Font).Width / Tema.Olcek) + 30;
        }

        protected override void OnMouseEnter(EventArgs e) { ustunde = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { ustunde = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? Tema.Zemin : Parent.BackColor);
            Color zemin = !Enabled ? Color.FromArgb(0xEC, 0xEE, 0xF2) : birincil ? (ustunde ? Color.FromArgb(0x1D, 0x4E, 0xD8) : Tema.Vurgu)
                        : ustunde ? Tema.VurguAcik : Color.White;
            Color yazi = !Enabled ? Color.FromArgb(0x9A, 0xA3, 0xB0) : birincil ? Color.White : Tema.Metin;
            using (var p = Tema.Yuvarlak(new Rectangle(0, 0, Width - 1, Height - 1), Tema.D(5)))
            using (var b = new SolidBrush(zemin))
            using (var k = new Pen(Focused && ShowFocusCues ? Tema.Vurgu : birincil && Enabled ? zemin : Color.FromArgb(0xC9, 0xD0, 0xDA), Focused && ShowFocusCues ? 2 : 1))
            { g.FillPath(b, p); g.DrawPath(k, p); }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, yazi, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    // Yuvarlak koseli beyaz kutu; Serit verilirse solunda renkli cizgi
    internal class Kart : Panel
    {
        public Color Serit = Color.Empty;
        public Kart()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Tema.Kart;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? Tema.Zemin : Parent.BackColor);
            using (var p = Tema.Yuvarlak(new Rectangle(0, 0, Width - 1, Height - 1), Tema.D(7)))
            using (var b = new SolidBrush(Tema.Kart))
            using (var k = new Pen(Tema.Cizgi))
            {
                g.FillPath(b, p);
                if (Serit != Color.Empty)
                {
                    var eski = g.Save(); g.SetClip(p);
                    using (var s = new SolidBrush(Serit)) g.FillRectangle(s, 0, 0, Tema.D(6), Height);
                    g.Restore(eski);
                }
                g.DrawPath(k, p);
            }
        }
    }

    // Kart ici: kucuk baslik + deger + aciklama
    internal class BilgiKarti : Kart
    {
        readonly string baslik;
        public string Deger = "", Alt = "", Seviye = "";
        public BilgiKarti(string baslik) { this.baslik = baslik; }
        public void Yaz(string deger, string alt, string seviye)
        {
            if (Deger == deger && Alt == alt && Seviye == seviye) return;
            Deger = deger; Alt = alt; Seviye = seviye; AccessibleName = baslik + ": " + deger + ". " + alt; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int x = Tema.D(14), w = Width - 2 * x;
            var renk = Tema.SeviyeRengi(Seviye);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var f1 = Tema.Yazi(8.5f)) using (var f2 = Tema.Yazi(10.5f, FontStyle.Bold)) using (var b = new SolidBrush(renk))
            {
                int nokta = Tema.D(8), y = Tema.D(12);
                TextRenderer.DrawText(e.Graphics, baslik, f1, new Rectangle(x, y, w, f1.Height), Tema.Soluk, TextFormatFlags.NoPadding);
                y += f1.Height + Tema.D(5);
                e.Graphics.FillEllipse(b, x, y + (f2.Height - nokta) / 2, nokta, nokta);
                TextRenderer.DrawText(e.Graphics, Deger, f2, new Rectangle(x + nokta + Tema.D(6), y, w - nokta - Tema.D(6), f2.Height), Tema.Metin,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                y += f2.Height + Tema.D(4);
                TextRenderer.DrawText(e.Graphics, Alt, f1, new Rectangle(x, y, w, Height - y - Tema.D(8)), Tema.Soluk,
                    TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
    }

    // Icerigi degismedikce DOKUNULMAYAN liste. Eskiden 2 saniyede bir silinip dolduruluyordu:
    // secilen yazicinin secimi ve kaydirma yeri kayboluyor, dugmeler "once yazici secin" diyordu.
    internal class Liste : ListView
    {
        readonly int[] oranlar;
        string imza = "";

        public Liste(string[] basliklar, int[] oranlar)
        {
            this.oranlar = oranlar;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            View = View.Details; FullRowSelect = true; MultiSelect = false; HideSelection = false; OwnerDraw = true; ShowItemToolTips = true;
            BorderStyle = BorderStyle.None; HeaderStyle = ColumnHeaderStyle.Nonclickable; Dock = DockStyle.Fill;
            Font = Tema.Yazi(9f); BackColor = Tema.Kart; ForeColor = Tema.Metin;
            SmallImageList = new ImageList { ImageSize = new Size(1, Math.Min(256, Tema.D(28))) };   // satir yuksekligi
            foreach (var b in basliklar) Columns.Add(b, 100);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Genislet(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Genislet(); }
        void Genislet()
        {
            if (Columns.Count == 0) return;
            int w = ClientSize.Width, top = oranlar.Sum(), kullanilan = 0;
            for (int i = 0; i < Columns.Count; i++)
            {
                int g = i == Columns.Count - 1 ? w - kullanilan : w * oranlar[i] / top;
                if (Columns[i].Width != g && g > 0) Columns[i].Width = g;
                kullanilan += g;
            }
        }

        // satir: hucreler; seviye son sutunun rengini, kalin yaziyi belirler
        public void Doldur(List<string[]> satirlar, List<string> seviyeler, List<object> etiketler, string bosMetin)
        {
            string yeni = string.Join("\n", satirlar.Select((s, i) => string.Join("\t", s) + "\t" + seviyeler[i]).ToArray());
            if (yeni == imza && Items.Count > 0) return;
            object secili = SelectedItems.Count > 0 ? SelectedItems[0].Tag : null;
            int ust = 0; try { ust = TopItem == null ? 0 : TopItem.Index; } catch { }
            imza = yeni;
            BeginUpdate();
            Items.Clear();
            for (int i = 0; i < satirlar.Count; i++)
            {
                var it = new ListViewItem(satirlar[i]) { Tag = etiketler == null ? (object)i : etiketler[i], Name = seviyeler[i], ToolTipText = satirlar[i][satirlar[i].Length - 1] };
                Items.Add(it);
                if (secili != null && secili.Equals(it.Tag)) it.Selected = true;
            }
            if (satirlar.Count == 0) Items.Add(new ListViewItem(new[] { bosMetin }) { Name = "bos" });
            EndUpdate();
            try { if (ust > 0 && ust < Items.Count) TopItem = Items[ust]; } catch { }
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Tema.Kart)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var k = new Pen(Tema.Cizgi)) e.Graphics.DrawLine(k, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            using (var f = Tema.Yazi(8.5f))
                TextRenderer.DrawText(e.Graphics, e.Header.Text, f, Ic(e.Bounds), Tema.Soluk, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        static Rectangle Ic(Rectangle r) { return new Rectangle(r.X + Tema.D(6), r.Y, Math.Max(0, r.Width - Tema.D(10)), r.Height); }
        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            string sv = e.Item.Name; bool sec = e.Item.Selected && sv != "bos";
            var alan = e.Bounds;
            if (sv == "bos") alan.Width = ClientSize.Width;
            using (var b = new SolidBrush(sec ? Tema.VurguAcik : Tema.Kart)) e.Graphics.FillRectangle(b, alan);
            using (var k = new Pen(Color.FromArgb(0xEE, 0xF1, 0xF5))) e.Graphics.DrawLine(k, alan.Left, alan.Bottom - 1, alan.Right, alan.Bottom - 1);
            bool son = e.ColumnIndex == Columns.Count - 1;
            Color renk = sv == "bos" ? Tema.Soluk : son ? Tema.SeviyeRengi(sv.TrimEnd('*')) : Tema.Metin;
            bool kalin = son && sv != "bos" || sv.EndsWith("*") && e.ColumnIndex == 0;
            using (var f = Tema.Yazi(9f, kalin ? FontStyle.Bold : FontStyle.Regular))
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, f, Ic(alan), renk, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    internal class MenuDugmesi : Button
    {
        readonly string simge; public bool Secili;
        bool ustunde;
        public MenuDugmesi(string metin, string simge)
        {
            this.simge = simge; Text = metin; Dock = DockStyle.Top; Height = 42; Cursor = Cursors.Hand; Font = Tema.Yazi(10f);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnMouseEnter(EventArgs e) { ustunde = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { ustunde = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Secili || ustunde || Focused && ShowFocusCues ? Tema.MenuSecili : Tema.Menu);
            if (Secili) using (var b = new SolidBrush(Color.FromArgb(0x60, 0xA5, 0xFA))) g.FillRectangle(b, 0, 0, Tema.D(4), Height);
            Color renk = Secili ? Color.White : Color.FromArgb(0xC3, 0xCC, 0xDA);
            int x = Tema.D(18);
            if (Tema.SimgeVar)
            {
                using (var f = Tema.Yazi(11f, FontStyle.Regular, "Segoe MDL2 Assets"))
                    TextRenderer.DrawText(g, simge, f, new Rectangle(x, 0, Tema.D(26), Height), renk, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                x += Tema.D(30);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), renk, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ VERI (pencereden bagimsiz, test edilir)
    internal class IsSatiri { public DateTime Zaman; public string Dosya, Belge, Yazici, Durum, Seviye, Neden; }

    static string[] isDosyaSatirlari = new string[0];
    static string isDosyaImza;

    // Bir is = BIR satir: "takildi" sonra "basildi" olduysa yalniz son sonuc gosterilir
    internal static List<IsSatiri> IsListesi(int adet)
    {
        var l = new List<IsSatiri>();
        var izl = IzlenenKopya().Where(i => !i.Takildi).ToList();
        foreach (var i in izl)
            l.Add(new IsSatiri { Zaman = i.Baslangic, Dosya = i.Dosya, Belge = GorunenBelgeAdi(i.Dosya), Yazici = i.Yazici, Durum = "Yazdırılıyor", Seviye = "bilgi", Neden = "" });
        try
        {
            foreach (var f in new DirectoryInfo(jobsDir).GetFiles().Where(x => !x.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !x.Name.StartsWith(".")))
                l.Add(new IsSatiri { Zaman = f.CreationTime, Dosya = f.Name, Belge = GorunenBelgeAdi(f.Name), Yazici = "", Durum = "Sırada", Seviye = "bilgi", Neden = "" });
        }
        catch { }
        try
        {
            var fi = new FileInfo(printedCsv);
            string im = printedCsv + (fi.Exists ? fi.Length + "|" + fi.LastWriteTimeUtc.Ticks : "yok");
            if (im != isDosyaImza)
            {
                string[] tum = new string[0];
                if (fi.Exists)
                    using (var fs = new FileStream(printedCsv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs))
                        tum = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                isDosyaSatirlari = tum.Skip(Math.Max(0, tum.Length - 400)).ToArray(); isDosyaImza = im;
            }
            var gorulen = new HashSet<string>(izl.Select(i => i.Dosya), StringComparer.OrdinalIgnoreCase);
            for (int n = isDosyaSatirlari.Length - 1; n >= 0 && l.Count < adet; n--)
            {
                var a = CsvAyir(isDosyaSatirlari[n]);
                if (a.Length < 5 || !gorulen.Add(a[2])) continue;
                DateTime t; DateTime.TryParse(a[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t);
                int ay = a[3].IndexOf(" \\ ");
                bool hata = a[4].StartsWith("HATA", StringComparison.OrdinalIgnoreCase), iptal = a[4] == "IPTAL";
                l.Add(new IsSatiri { Zaman = t, Dosya = a[2], Belge = GorunenBelgeAdi(a[2]), Yazici = iptal ? "" : ay >= 0 ? a[3].Substring(ay + 3) : a[3],
                    Durum = hata ? "Basılamadı" : iptal ? "İptal edildi" : "Basıldı", Seviye = hata ? "hata" : iptal ? "uyari" : "iyi",
                    Neden = hata ? IlkBuyuk(Tr(a[4].Substring(4).TrimStart(':', ' '))) : "" });
            }
        }
        catch { }
        return l.OrderByDescending(x => x.Zaman).ToList();
    }

    static string IlkBuyuk(string s)
    {
        return string.IsNullOrEmpty(s) ? "" : s.Substring(0, 1).ToUpper(new System.Globalization.CultureInfo("tr-TR")) + s.Substring(1);
    }

    // Yazicinin son saglik kaydi { durum, hata, kuyruk }; bilinmiyorsa null
    static Dictionary<string, string[]> YaziciSaglik()
    {
        var d = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var ln in (sonYaziciRapor ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            { var a = CsvAyir(ln); if (a.Length >= 4) d[a[0]] = new[] { a[1], a[2], a[3] }; }
        }
        catch { }
        return d;
    }

    static bool YaziciSorunlu(string[] s) { return s != null && (s[1].Length > 0 || s[0] == "Cevrimdisi" || s[0] == "Durduruldu"); }

    static string HedefYazici()
    {
        var l = KisiselYaziciListesi();
        return l.Count > 0 ? l[0] : (WindowsVarsayilanYazici() ?? "");
    }

    // "Su an her sey yolunda mi, degilse ne yapmaliyim?" -> { seviye, baslik, aciklama }
    internal static string[] GenelDurum(List<IsSatiri> isler, string yazici, string[] saglik, bool bagli, string baglantiMetni, DateTime simdi)
    {
        var son = isler.FirstOrDefault(i => i.Durum != "Sırada");
        var bekleyen = isler.Where(i => i.Durum == "Sırada").ToList();
        if (son != null && son.Seviye == "hata" && simdi - son.Zaman < TimeSpan.FromHours(24))
            return new[] { "hata", "Son iş basılamadı: " + son.Belge, (son.Neden.Length > 0 ? son.Neden + ". " : "") + "Yazıcı: " + son.Yazici + ". \"Sınama gönder\" ile yazıcıyı deneyebilirsiniz." };
        if (yazici.Length == 0)
            return new[] { "uyari", "Yazıcı seçilmemiş", "\"Yazıcılar\" bölümünden işlerin gideceği yazıcıyı seçin." };
        if (YaziciSorunlu(saglik))
            return new[] { "uyari", "Yazıcınız sorun bildiriyor", yazici + ": " + Tr(saglik[0]) + (saglik[1].Length > 0 ? " – " + Tr(saglik[1]) : "") + ". Gelen işler yazıcı düzelince basılır." };
        if (!bagli)
            return new[] { "uyari", "Sunucuya bağlı değil", Tr(baglantiMetni) + " Bağlantı kurulunca bekleyen işler kendiliğinden gelir." };
        if (bekleyen.Count > 0 && simdi - bekleyen.Min(b => b.Zaman) > TimeSpan.FromMinutes(2))
            return new[] { "uyari", bekleyen.Count + " iş basılmayı bekliyor", "İşler bu bilgisayara geldi ama henüz basılmadı. Uzun sürerse \"Hatalar\" bölümüne bakın." };
        if (son != null && son.Seviye == "bilgi")
            return new[] { "bilgi", "Yazdırılıyor: " + son.Belge, son.Yazici + " yazıcısından çıkması bekleniyor." };
        return new[] { "iyi", "Her şey yolunda", "Sunucuya bağlı. Gelen işler " + yazici + " yazıcısından çıkar." };
    }

    // Metin kutusu + ustunde aciklama ve kopyala dugmesi
    static Control MetinSayfasi(TextBox kutu, string kopyalaMetni, string aciklama)
    {
        kutu.Multiline = true; kutu.ReadOnly = true; kutu.WordWrap = false; kutu.ScrollBars = ScrollBars.Both; kutu.BorderStyle = BorderStyle.None;
        kutu.Dock = DockStyle.Fill; kutu.BackColor = Tema.Kart; kutu.ForeColor = Tema.Metin; kutu.Font = Tema.Yazi(9f, FontStyle.Regular, "Consolas");
        var kart = new Kart { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 6, 6) };
        kart.Controls.Add(kutu);
        var ust = new Panel { Dock = DockStyle.Top, Height = 44 };
        var b = new Dugme(kopyalaMetni) { Dock = DockStyle.Right };
        KopyalaBagla(b, kutu, kopyalaMetni);
        var sag = new Panel { Dock = DockStyle.Right, Width = b.Width, Padding = new Padding(0, 0, 0, 12) };
        sag.Controls.Add(b); b.Dock = DockStyle.Fill;
        ust.Controls.Add(new Label { Dock = DockStyle.Fill, Text = aciklama, ForeColor = Tema.Soluk, Padding = new Padding(0, 6, 0, 0), AutoEllipsis = true });
        ust.Controls.Add(sag);
        var p = new Panel { Dock = DockStyle.Fill };
        p.Controls.Add(kart); p.Controls.Add(ust);
        return p;
    }

    // ------------------------------------------------------------------ DURUM PENCERESI
    class DurumPenceresi : Form
    {
        readonly Panel icerik = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 0, 22, 18) };
        readonly Label baslik = new Label(), lblBagli = new Label();
        readonly List<MenuDugmesi> menuler = new List<MenuDugmesi>();
        readonly Dictionary<string, Control> sayfalar = new Dictionary<string, Control>();
        string acik = "";

        readonly Kart ozet = new Kart { Dock = DockStyle.Top, Height = 84, Padding = new Padding(22, 12, 14, 8) };
        readonly Label ozetBaslik = new Label(), ozetMetin = new Label();
        readonly BilgiKarti kSunucu = new BilgiKarti("Sunucu"), kYazici = new BilgiKarti("Yazıcınız"), kIs = new BilgiKarti("Son iş");
        readonly Liste lvIs = new Liste(new[] { "Zaman", "Belge", "Yazıcı", "Durum" }, new[] { 15, 33, 28, 24 });
        readonly Liste lvYazici = new Liste(new[] { "Yazıcı", "Kullanım", "Kuyruk", "Durum" }, new[] { 42, 20, 10, 28 });
        readonly Label lblHedef = new Label();
        readonly TextBox txtLog = new TextBox(), txtHata = new TextBox();
        readonly System.Windows.Forms.Timer zamanlayici = new System.Windows.Forms.Timer { Interval = 2000 };

        public DurumPenceresi()
        {
            Text = "Print360";
            Font = Tema.Yazi(9f); BackColor = Tema.Zemin; ForeColor = Tema.Metin;
            ClientSize = new Size(960, 600); MinimumSize = new Size(840, 520);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = SimgeYukle(); } catch { }

            sayfalar["genel"] = GenelSayfa(); sayfalar["yazici"] = YaziciSayfasi();
            sayfalar["gunluk"] = MetinSayfasi(txtLog, "Günlüğü kopyala", "Son 200 satır, en yenisi üstte. Bir kısmını seçerseniz yalnız o kısım kopyalanır.");
            sayfalar["hata"] = MetinSayfasi(txtHata, "Hataları kopyala", "Son 500 satır, en yenisi üstte. Bir kısmını seçerseniz yalnız o kısım kopyalanır.");
            foreach (var s in sayfalar.Values) { s.Dock = DockStyle.Fill; s.Visible = false; icerik.Controls.Add(s); }

            baslik.Dock = DockStyle.Top; baslik.Height = 58; baslik.Font = Tema.Yazi(15f, FontStyle.Bold); baslik.TextAlign = ContentAlignment.MiddleLeft;
            baslik.Padding = new Padding(19, 4, 0, 0);
            Controls.Add(icerik); Controls.Add(baslik); Controls.Add(YanMenu());

            FormClosing += delegate(object s, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };   // tepside calismaya devam eder
            VisibleChanged += delegate { if (Visible) Yenile(); };
            zamanlayici.Tick += delegate { if (Visible && WindowState != FormWindowState.Minimized) Yenile(); };
            Tema.Uygula(this);
            Ac("genel");
            zamanlayici.Start();
        }

        protected override void Dispose(bool d) { if (d) zamanlayici.Dispose(); base.Dispose(d); }

        Control YanMenu()
        {
            var p = new Panel { Dock = DockStyle.Left, Width = 196, BackColor = Tema.Menu };
            var marka = new Label { Dock = DockStyle.Top, Height = 48, Text = "Print360", ForeColor = Color.White, Font = Tema.Yazi(15f, FontStyle.Bold),
                                    TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(14, 0, 0, 0) };
            lblBagli.Dock = DockStyle.Top; lblBagli.Height = 44; lblBagli.Padding = new Padding(16, 4, 4, 0); lblBagli.Font = Tema.Yazi(8.5f); lblBagli.AutoEllipsis = true;

            Func<string, string, string, Action, MenuDugmesi> ekle = (ad, metin, simge, tik) =>
            {
                var b = new MenuDugmesi(metin, simge) { Name = ad };
                b.Click += delegate { tik(); };
                menuler.Add(b); return b;
            };
            ekle("genel", "Genel bakış", "\uE80F", () => Ac("genel"));
            ekle("yazici", "Yazıcılar", "\uE749", () => Ac("yazici"));
            ekle("gunluk", "Günlük", "\uE8A5", () => Ac("gunluk"));
            ekle("hata", "Hatalar", "\uE7BA", () => Ac("hata"));
            ekle("", "Sunucu bağlantısı", "\uE839", () => BaglantiAraciAc(false));
            ekle("", "Hata raporu", "\uE9D9", () => HataRaporunuGoster());
            for (int i = menuler.Count - 1; i >= 0; i--) { menuler[i].TabIndex = i; p.Controls.Add(menuler[i]); }
            p.Controls.Add(lblBagli); p.Controls.Add(marka);

            string m = "Sürüm " + Surum.V + "\nGPL-3.0, açık kaynak\nÖmer ÇARNAÇAR\nE-posta  ·  LinkedIn";
            var alt = new LinkLabel { Dock = DockStyle.Bottom, Height = 84, Text = m, ForeColor = Color.FromArgb(0x93, 0x9F, 0xB2), LinkColor = Color.FromArgb(0x93, 0xC5, 0xFD),
                                      ActiveLinkColor = Color.White, Padding = new Padding(16, 0, 0, 0), Font = Tema.Yazi(8.5f), LinkBehavior = LinkBehavior.HoverUnderline };
            alt.Links.Clear();
            alt.Links.Add(m.IndexOf("E-posta"), 7, "mail"); alt.Links.Add(m.IndexOf("LinkedIn"), 8, "linkedin");
            alt.LinkClicked += delegate(object s, LinkLabelLinkClickedEventArgs e) { if ((string)e.Link.LinkData == "mail") MailAc(); else LinkedInAc(); };
            p.Controls.Add(alt);
            return p;
        }

        Control GenelSayfa()
        {
            ozetBaslik.Dock = DockStyle.Top; ozetBaslik.Height = 26; ozetBaslik.Font = Tema.Yazi(12f, FontStyle.Bold); ozetBaslik.AutoEllipsis = true;
            ozetMetin.Dock = DockStyle.Fill; ozetMetin.ForeColor = Tema.Soluk; ozetMetin.AutoEllipsis = true;
            foreach (var l in new[] { ozetBaslik, ozetMetin }) { l.BackColor = Tema.Kart; l.UseMnemonic = false; }
            ozet.Controls.Add(ozetMetin); ozet.Controls.Add(ozetBaslik);

            var uc = new TableLayoutPanel { Dock = DockStyle.Top, Height = 112, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 12, 0, 0) };
            var kartlar = new Control[] { kSunucu, kYazici, kIs };
            for (int i = 0; i < 3; i++)
            {
                uc.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
                kartlar[i].Dock = DockStyle.Fill; kartlar[i].Margin = new Padding(i * 4, 0, (2 - i) * 4, 0);   // uc kart esit genislikte
                uc.Controls.Add(kartlar[i], i, 0);
            }

            var dugmeler = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(0, 12, 0, 0), WrapContents = false };
            var sinama = new Dugme("Sınama gönder", true); sinama.Click += delegate { SinamaAc(HedefYazici()); };
            var klasor = new Dugme("Yazdırma klasörü"); klasor.Click += delegate { try { Process.Start("explorer.exe", jobsDir); } catch { } };
            var rapor = new Dugme("Hata raporu"); rapor.Click += delegate { HataRaporunuGoster(); };
            dugmeler.Controls.AddRange(new Control[] { sinama, rapor, klasor });

            var kart = new Kart { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8) };
            kart.Controls.Add(lvIs);
            var p = new Panel();
            p.Controls.Add(kart); p.Controls.Add(dugmeler); p.Controls.Add(uc); p.Controls.Add(ozet);
            return p;
        }

        Control YaziciSayfasi()
        {
            lblHedef.Dock = DockStyle.Top; lblHedef.Height = 44; lblHedef.ForeColor = Tema.Soluk; lblHedef.AutoEllipsis = true; lblHedef.UseMnemonic = false;
            var kart = new Kart { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8) };
            kart.Controls.Add(lvYazici);

            var alt = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(0, 14, 0, 0), WrapContents = false };
            Action<string, bool, Action<string>> ekle = (metin, birincil, is_) =>
            {
                var b = new Dugme(metin, birincil);
                b.Click += delegate
                {
                    string ad = lvYazici.SelectedItems.Count == 0 ? null : lvYazici.SelectedItems[0].Tag as string;
                    if (ad == null) { MessageBox.Show(this, "Önce listeden bir yazıcı seçin.", "Print360", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                    is_(ad); Yenile();
                };
                alt.Controls.Add(b);
            };
            ekle("Sınama gönder", true, SinamaAc);
            ekle("1. sıra yap", false, KisiselYaziciBirinciYap);
            ekle("Yedek olarak ekle", false, KisiselYaziciYedekEkle);
            ekle("Sıradan çıkar", false, KisiselYaziciCikar);
            var vars = new Dugme("Windows varsayılanına dön");
            vars.Click += delegate
            {
                string v = WindowsVarsayilanYazici();
                if (string.IsNullOrEmpty(v)) { MessageBox.Show(this, "Windows varsayılan yazıcısı bulunamadı ya da sanal bir yazıcı.", "Print360", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                KisiselYaziciListesiYaz(new List<string> { v }); Yenile();
            };
            alt.Controls.Add(vars);
            var p = new Panel();
            p.Controls.Add(kart); p.Controls.Add(alt); p.Controls.Add(lblHedef);
            return p;
        }

        void SinamaAc(string yazici)
        {
            if (string.IsNullOrEmpty(yazici)) { Ac("yazici"); MessageBox.Show(this, "Önce işlerin gideceği yazıcıyı seçin.", "Print360", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using (var f = new SinamaFormu(yazici)) f.ShowDialog(this);
        }

        internal void Ac(string ad)
        {
            acik = ad;
            foreach (var s in sayfalar) s.Value.Visible = s.Key == ad;
            foreach (var m in menuler) { m.Secili = m.Name == ad && ad.Length > 0; m.Invalidate(); if (m.Secili) baslik.Text = m.Text; }
            Yenile();
        }

        internal void Yenile()
        {
            try
            {
                lblBagli.Text = (durumOk ? "● Bağlı" : "● Bağlı değil") + "\n" + Environment.MachineName;
                lblBagli.ForeColor = durumOk ? Color.FromArgb(0x4A, 0xDE, 0x80) : Color.FromArgb(0xFC, 0xA5, 0xA5);
                if (acik == "genel") YenileGenel();
                else if (acik == "yazici") YenileYazicilar();
                else if (acik == "gunluk") MetinDoldur(logFile, txtLog, 200, "Günlük henüz boş.");
                else if (acik == "hata") MetinDoldur(HataDosyasi, txtHata, 500, "Kayıtlı hata yok.");
            }
            catch (Exception ex) { Ayr("Durum penceresi yenilenemedi: " + ex.Message); }
        }

        void YenileGenel()
        {
            var isler = IsListesi(200);
            string yazici = HedefYazici();
            string[] sag; YaziciSaglik().TryGetValue(yazici, out sag);
            string bagMetin = (durumMetin ?? "").Trim(); if (bagMetin.Length > 0 && !bagMetin.EndsWith(".")) bagMetin += ".";
            var g = GenelDurum(isler, yazici, sag, durumOk, bagMetin, DateTime.Now);
            var renk = Tema.SeviyeRengi(g[0]);
            if (ozet.Serit != renk) { ozet.Serit = renk; ozet.Invalidate(); }
            ozetBaslik.Text = g[1]; ozetBaslik.ForeColor = renk; ozetMetin.Text = g[2];

            string adres = (durumKanal ?? "").Replace("https://", "");
            string temas = durumZaman == default(DateTime) ? "Henüz temas yok" : "Son temas " + durumZaman.ToString("HH:mm:ss");
            kSunucu.Yaz(durumOk ? "Bağlı" : "Bağlı değil", (durumOk && adres.Length > 0 ? adres + "\n" : "") + temas + (rdpAcik ? " · RDP açık" : " · RDP oturumu yok"), durumOk ? "iyi" : "hata");
            int n; int.TryParse(sag == null ? "0" : sag[2], out n);
            kYazici.Yaz(yazici.Length > 0 ? yazici : "Seçilmemiş", yazici.Length == 0 ? "Yazıcılar bölümünden seçin"
                : (sag == null ? "Durumu henüz okunmadı" : Tr(sag[0]) + (sag[1].Length > 0 ? " – " + Tr(sag[1]) : "")) + (n > 0 ? "\nKuyrukta " + n + " iş" : ""),
                yazici.Length == 0 || YaziciSorunlu(sag) ? "uyari" : sag == null || sag[0] == "Bilinmiyor" ? "" : "iyi");
            var son = isler.FirstOrDefault();
            if (son == null) kIs.Yaz("Henüz iş yok", "Gelen işler burada görünür", "");
            else kIs.Yaz(son.Durum, son.Belge + "\n" + son.Zaman.ToString("dd.MM.yyyy HH:mm"), son.Seviye);

            lvIs.Doldur(isler.Select(i => new[] { i.Zaman.ToString("dd.MM HH:mm:ss"), i.Belge, i.Yazici, i.Durum + (i.Neden.Length > 0 ? ": " + i.Neden : "") }).ToList(),
                        isler.Select(i => i.Seviye).ToList(), isler.Select(i => (object)i.Dosya).ToList(), "Henüz iş gelmedi.");
        }

        void YenileYazicilar()
        {
            var sira = KisiselYaziciListesi(); var saglik = YaziciSaglik();
            string vars = ""; try { vars = new System.Drawing.Printing.PrinterSettings().PrinterName; } catch { }
            lblHedef.Text = sira.Count == 0 ? "Bir yazıcı seçip \"1. sıra yap\" deyin. Seçim yapılmazsa işler Windows varsayılanına gider."
                : "İşler \"" + sira[0] + "\" yazıcısına gider." + (sira.Count > 1 ? " O kullanılamazsa sırayla: " + string.Join(", ", sira.Skip(1).ToArray()) + "." : " Yedek yazıcı eklenmemiş.");
            var satir = new List<string[]>(); var sev = new List<string>(); var et = new List<object>();
            foreach (string ad in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
            {
                string[] s; saglik.TryGetValue(ad, out s);
                int sn = sira.FindIndex(x => x.Equals(ad, StringComparison.OrdinalIgnoreCase)) + 1;
                string kul = sn == 1 ? "1. sıra" : sn > 1 ? sn + ". sıra (yedek)" : ad.Equals(vars, StringComparison.OrdinalIgnoreCase) ? "Windows varsayılanı" : "";
                bool sanal = SanalYazici(ad);
                satir.Add(new[] { ad, kul, s == null ? "" : s[2], sanal ? "Sanal yazıcı" : s == null ? "Okunuyor" : Tr(s[0]) + (s[1].Length > 0 ? " – " + Tr(s[1]) : "") });
                sev.Add((sanal || s == null || s[0] == "Bilinmiyor" && s[1].Length == 0 ? "" : YaziciSorunlu(s) ? "hata" : "iyi") + (sn == 1 ? "*" : ""));
                et.Add(ad);
            }
            lvYazici.Doldur(satir, sev, et, "Bu bilgisayarda kurulu yazıcı yok.");
        }

        static void MetinDoldur(string dosya, TextBox kutu, int adet, string bos)
        {
            // Kullanici metin seciyorken yenileme secimi silmesin
            if (kutu.Focused && kutu.SelectionLength > 0) return;
            string yeni = bos;
            if (File.Exists(dosya))
            {
                string[] tum;
                using (var fs = new FileStream(dosya, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    tum = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (tum.Length > 0) yeni = string.Join("\r\n", tum.Skip(Math.Max(0, tum.Length - adet)).Reverse().ToArray());
            }
            if (kutu.Text != yeni) { kutu.Text = yeni; kutu.Select(0, 0); }
        }
    }
}
