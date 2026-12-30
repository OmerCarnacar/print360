// ============================================================
//  Print360 - RDP Yazdirma ve Yonetim Cozumu
//  Gelistirici : Omer CARNACAR  <omer.carnacar@outlook.com.tr>
//  LinkedIn    : https://www.linkedin.com/in/omercarnacar/
//  Lisans      : GPL-3.0-or-later, acik kaynak (bkz. LICENSE, NOTICE)
//  Telif       : (c) 2026 Omer CARNACAR
// ============================================================
// Print360 - MSSQL veritabani katmani (ServerAgent, Dashboard ve Panel'e birlikte derlenir)
// Baglanti ayarlari: C:\Print360\db.ini  (Server=, Database=, User=, Password=)
// SQL erisilemezse cagiran kod CSV'ye geri duser (cift kayit stratejisi).
using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;

static class Db
{
    static string cs;
    public static string Err;
    // Panel dinleme portlari (db.ini'den okunur; varsayilan 8360/8443)
    public static string HttpPort = "8360", HttpsPort = "8443";
    // RDP Virtual Channel ile is tasima (kanal mantigi) - VARSAYILAN ACIK.
    // Kanal 1. tercihtir: is RDP tunelinden gider, IP/port/HTTPS/firewall gerekmez.
    // Istemcide eklenti yoksa kanal acilmaz, sistem OTOMATIK HTTPS kuyruguna duser.
    // db.ini'de VirtualChannel=0 ile tamamen kapatilabilir.
    public static bool VChannelAcik = false;   // varsayilan KAPALI; db.ini VirtualChannel=1 acar
    // RDP oturumunda hangi Print360 yazicisi VARSAYILAN olsun (db.ini VarsayilanYazici=):
    //   dogrudan (varsayilan) = "Print360 - <user>"      -> istemcinin VARSAYILAN yazicisina sessiz baski
    //   sec                   = "Print360 Yazici Sec.."  -> yazici secim penceresi acilir
    //   pdf                   = "Print360 PDF - <user>"  -> istemcide PDF olarak acilir
    public static string VarsayilanYaziciModu = "dogrudan";

    // Test ortami icin yonlendirilebilir yollar (uretimde degismez)
    public static string DbIniYolu = @"C:\Print360\db.ini";

    public static string ConnStr()
    {
        if (cs != null) return cs;
        // Varsayilanlar: yerel makine + BOS sifre. MSSQL istege baglidir; bilgiler
        // db.ini'de yoksa baglanti kurulamaz ve sistem otomatik SQLite'a duser.
        // (Koda gomulu varsayilan sifre BIRAKILMAZ - guvenlik.)
        string server = Environment.MachineName, db = "Print360", user = "sa", pwd = "";
        try
        {
            string f = DbIniYolu;
            if (File.Exists(f))
                foreach (var l in File.ReadAllLines(f))
                {
                    var p = l.Split(new[] { '=' }, 2);
                    if (p.Length != 2) continue;
                    var k = p[0].Trim().ToLowerInvariant(); var v = p[1].Trim();
                    if (k == "server") server = v;
                    else if (k == "database") db = v;
                    else if (k == "user") user = v;
                    else if (k == "password") pwd = v;
                    else if (k == "httpport" && v.Length > 0) HttpPort = v;
                    else if (k == "httpsport" && v.Length > 0) HttpsPort = v;
                    else if (k == "kuyruksaat") { int ks; if (int.TryParse(v, out ks) && ks > 0) Kuyruk.SureSaat = ks; }
                    else if (k == "virtualchannel") VChannelAcik = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));
                    else if (k == "varsayilanyazici" && v.Length > 0) VarsayilanYaziciModu = v.ToLowerInvariant();
                }
        }
        catch { }
        // MSSQL YALNIZCA GERCEKTEN YAPILANDIRILDIYSA denenir: sunucu VE parola dolu.
        // Kurulum her sunucuda db.ini'ye "Server=<makine>, User=sa, Password=(bos)"
        // yaziyordu; panel her acilista ve dakikada bir yerel SQL Server'a 'sa' ile
        // BOS PAROLAYLA giris deniyordu. Sunucuda SQL Server varsa (ERP sunuculari)
        // bu, basarisiz giris denetim kayitlari ve guvenlik uyarilari uretiyor,
        // parola politikasi aciksa 'sa' hesabini KILITLEYEBILIYORDU. Bos parolayla
        // 'sa' zaten gecerli bir yapilandirma degildir.
        _mssqlIstendi = server.Length > 0 && pwd.Length > 0;
        cs = BaglantiDizesi(server, db, user, pwd, 4);
        return cs;
    }

    // Degerler KACISLANARAK birlestirilir: ";" iceren parola (ornek "Ab;12") eskiden dizeyi
    // bolup baglantiyi bozuyordu; sistem MSSQL yerine sessizce SQLite'a dusuyordu.
    internal static string BaglantiDizesi(string server, string db, string user, string pwd, int zamanAsimi)
    {
        try
        {
            return new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = db, UserID = user,
                                                    Password = pwd, ConnectTimeout = zamanAsimi }.ConnectionString;
        }
        catch { return "Server=" + server + ";Database=" + db + ";Connect Timeout=" + zamanAsimi; }
    }

    // ============================================================
    //  IKI MOTORLU VERI KATMANI
    //    MsSql  : db.ini'deki MSSQL sunucusuna baglanilabiliyorsa
    //    Sqlite : MSSQL yoksa  ->  C:\Print360\data\print360.db  (KURULUM GEREKMEZ)
    //  Cagiran kodun tamami T-SQL yazar; SQLite'a giderken CevirSqlite()
    //  ile lehce farklari (TOP, GETDATE, ISNULL, IF EXISTS...) cevrilir.
    //  Ikisi de yoksa CSV/dosya deposu devreye girer (mevcut davranis).
    // ============================================================
    public enum DbMotor { Yok, MsSql, Sqlite }
    static DbMotor _motor = DbMotor.Yok;
    static bool _motorBelirlendi;
    static readonly object _mKilit = new object();
    // Veritabani data\ alt klasorundedir: kullanici oturumundaki ajanlar buraya yazar, kok klasor ise
    // (calistirilabilir dosyalar) kullanicilara salt okunurdur. Kurulum eski kok dosyasini tasir;
    // tasinamadiysa eski yer kullanilmaya devam eder (tum surecler ayni dosyayi gorsun).
    public static string SqliteDosya = SqliteYolu(@"C:\Print360");   // testler gecici dosyaya yonlendirir

    public static string SqliteYolu(string kok)
    {
        string yeni = Path.Combine(kok, @"data\print360.db"), eski = Path.Combine(kok, "print360.db");
        return !File.Exists(yeni) && File.Exists(eski) ? eski : yeni;
    }

    public static DbMotor Motor { get { MotorBelirle(false); MssqlYenidenDene(); return _motor; } }

    // MOTOR SECIMI "BIR KEZ KARAR VER, SONRA SORMA" OLMAMALI.
    // Motor ilk sorguda seciliyordu. Sunucu yeniden basladiginda panel servisi
    // SQL Server'dan ONCE ayaga kalkarsa MSSQL'e baglanamaz, SQLite'a duser ve
    // surec kapanana kadar orada KALIRDI: panelde gecmis bos gorunur, istemci
    // anahtarlari "kayitsiz" olur, veri iki veritabanina bolunurdu.
    // db.ini'de bir MSSQL sunucusu TANIMLIYSA ve su an ona bagli degilsek,
    // dakikada bir ARKA PLANDA yeniden denenir (cagiranlar bloke edilmez).
    static bool _mssqlIstendi;
    static DateTime _sonMssqlDeneme = DateTime.MinValue;
    static int _mssqlDeneniyor;

    static void MssqlYenidenDene()
    {
        if (_motor == DbMotor.MsSql || !_mssqlIstendi) return;
        if ((DateTime.Now - _sonMssqlDeneme).TotalSeconds < 60) return;
        if (System.Threading.Interlocked.Exchange(ref _mssqlDeneniyor, 1) == 1) return;
        _sonMssqlDeneme = DateTime.Now;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                using (var c = new SqlConnection(ConnStr())) c.Open();
                lock (_mKilit) { _motor = DbMotor.MsSql; Err = null; }
                Alert("Veritabani", "MSSQL'e yeniden baglanildi. Servis acilisinda MSSQL hazir degildi; "
                    + "aradaki kayitlar yerel SQLite dosyasinda kaldi (" + SqliteDosya + ").");
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref _mssqlDeneniyor, 0); }
        });
    }
    public static string MotorAdi
    {
        get
        {
            switch (Motor)
            {
                case DbMotor.MsSql: return "MSSQL";
                case DbMotor.Sqlite: return "SQLite (yerel dosya)";
                default: return "Dosya (CSV)";
            }
        }
    }

    // MSSQL yeniden denensin diye (panelden SQL kurulunca) sifirlanabilir
    public static void MotorSifirla() { lock (_mKilit) { _motorBelirlendi = false; cs = null; } }

    static void MotorBelirle(bool zorla)
    {
        lock (_mKilit)
        {
            if (_motorBelirlendi && !zorla) return;
            _motorBelirlendi = true;
            // 1) MSSQL (yalnizca db.ini'de sunucu VE parola tanimliysa - bkz. ConnStr)
            ConnStr();
            if (_mssqlIstendi)
            try
            {
                using (var c = new SqlConnection(ConnStr())) c.Open();
                _motor = DbMotor.MsSql; Err = null; return;
            }
            catch (Exception ex) { Err = ex.Message; }
            // 2) SQLite (yerel dosya - hicbir kurulum gerektirmez)
            try
            {
                SqliteHazirla();
                _motor = DbMotor.Sqlite; return;
            }
            catch (Exception ex)
            {
                Err = "SQLite baslatilamadi: " + ex.Message;
                _motor = DbMotor.Yok;
            }
        }
    }

    static System.Data.SQLite.SQLiteConnection SqliteAc()
    {
        var c = new System.Data.SQLite.SQLiteConnection(
            // Pooling: her sorgu yeni dosya baglantisi aciyordu (kalp atisi basina 4-5 kez).
            // WAL: okuyucular yaziciyi beklemez; es zamanli istemcide kilit beklemesi azalir.
            "Data Source=" + SqliteDosya + ";Version=3;BusyTimeout=5000;Pooling=True;Max Pool Size=50;Journal Mode=WAL;Synchronous=Normal;");
        c.Open();
        return c;
    }

    static void SqliteHazirla()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SqliteDosya));
        using (var c = SqliteAc())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = SQLITE_SEMA;
            cmd.ExecuteNonQuery();
        }
    }

    // SQLite semasi (T-SQL semasinin karsiligi)
    const string SQLITE_SEMA = @"
CREATE TABLE IF NOT EXISTS Jobs(Id INTEGER PRIMARY KEY AUTOINCREMENT, Tarih TEXT NOT NULL,
  Kullanici TEXT, Makine TEXT, Belge TEXT, Sayfa INTEGER DEFAULT 0, Dosya TEXT, Kagit TEXT,
  KB INTEGER DEFAULT 0, Durum TEXT DEFAULT 'OK');
CREATE TABLE IF NOT EXISTS Printed(Id INTEGER PRIMARY KEY AUTOINCREMENT, Tarih TEXT, Makine TEXT,
  Dosya TEXT, Yazici TEXT, Durum TEXT DEFAULT 'OK');
CREATE TABLE IF NOT EXISTS Heartbeat(Makine TEXT PRIMARY KEY, SonGorulme TEXT, Yazici TEXT,
  IP TEXT, KullaniciAdi TEXT, OS TEXT);
CREATE TABLE IF NOT EXISTS ConnLog(Id INTEGER PRIMARY KEY AUTOINCREMENT, Tarih TEXT, Olay TEXT);
CREATE TABLE IF NOT EXISTS Rules(Tip TEXT NOT NULL, Ad TEXT NOT NULL, Engel INTEGER NOT NULL DEFAULT 0,
  Kota INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(Tip,Ad));
CREATE TABLE IF NOT EXISTS PanelUsers(Kullanici TEXT PRIMARY KEY, SifreHash TEXT NOT NULL, Rol TEXT DEFAULT 'admin');
CREATE TABLE IF NOT EXISTS Alerts(Id INTEGER PRIMARY KEY AUTOINCREMENT, Tarih TEXT, Tur TEXT,
  Mesaj TEXT, Okundu INTEGER DEFAULT 0);
CREATE TABLE IF NOT EXISTS ClientKeys(Makine TEXT PRIMARY KEY, AnahtarHash TEXT NOT NULL,
  Olusturma TEXT DEFAULT (datetime('now','localtime')));
CREATE TABLE IF NOT EXISTS Costs(Kagit TEXT PRIMARY KEY, Fiyat REAL NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS PrinterHealth(Makine TEXT NOT NULL, Yazici TEXT NOT NULL, Durum TEXT,
  Hata TEXT, Kuyruk INTEGER DEFAULT 0, Guncelleme TEXT, PRIMARY KEY(Makine,Yazici));
CREATE TABLE IF NOT EXISTS JobQueue(Id INTEGER PRIMARY KEY AUTOINCREMENT, Makine TEXT, Dosya TEXT,
  Yol TEXT, BoyutKB INTEGER DEFAULT 0, SikistirilmisKB INTEGER DEFAULT 0, Olusturma TEXT,
  Durum TEXT DEFAULT 'BEKLIYOR', Alinma TEXT NULL);
CREATE INDEX IF NOT EXISTS ix_jobs_tarih ON Jobs(Tarih);
CREATE INDEX IF NOT EXISTS ix_printed_dosya ON Printed(Dosya);
CREATE INDEX IF NOT EXISTS ix_queue_makine ON JobQueue(Makine,Durum);";

    // ---- T-SQL -> SQLite lehce cevirisi ----
    // Kod tabaninda kullanilan yapilar sinirlidir; hepsi burada karsilanir.
    static string CevirSqlite(string sql)
    {
        string s = sql;
        // SELECT TOP n ...  ->  SELECT ... LIMIT n
        var m = System.Text.RegularExpressions.Regex.Match(
            s, @"^\s*SELECT\s+TOP\s+(\d+)\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success)
        {
            s = "SELECT " + s.Substring(m.Index + m.Length);
            s = s.TrimEnd().TrimEnd(';') + " LIMIT " + m.Groups[1].Value;
        }
        // Tarih/saat fonksiyonlari
        s = System.Text.RegularExpressions.Regex.Replace(s, @"CAST\s*\(\s*GETDATE\(\)\s+AS\s+DATE\s*\)",
            "date('now','localtime')", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s,
            @"DATEADD\s*\(\s*(\w+)\s*,\s*(-?\d+)\s*,\s*GETDATE\(\)\s*\)",
            mm => "datetime('now','localtime','" + mm.Groups[2].Value + " " + mm.Groups[1].Value.ToLowerInvariant() + "s')",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"GETDATE\(\)",
            "datetime('now','localtime')", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // ISNULL -> IFNULL
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\bISNULL\s*\(",
            "IFNULL(", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return s;
    }

    // "IF EXISTS(<kosul>) <A> ELSE <B>"  /  "IF NOT EXISTS(<kosul>) <A>"
    // SQLite bu yapiyi desteklemez -> kosul ayri sorgulanip A veya B calistirilir.
    static bool SqliteKosulluCalistir(string sql, object[] kv)
    {
        var bas = System.Text.RegularExpressions.Regex.Match(sql,
            @"^\s*IF\s+(NOT\s+)?EXISTS\s*\(",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!bas.Success) return false;
        bool degil = bas.Groups[1].Success;

        // Kosulun kapanis parantezini DENGELI tarayarak bul (ic ice parantez olabilir)
        int ac = bas.Index + bas.Length;   // ilk '(' den hemen sonrasi
        int derinlik = 1, i2 = ac;
        while (i2 < sql.Length && derinlik > 0)
        {
            if (sql[i2] == '(') derinlik++;
            else if (sql[i2] == ')') derinlik--;
            if (derinlik == 0) break;
            i2++;
        }
        if (derinlik != 0) return false;
        string kosul = sql.Substring(ac, i2 - ac);
        string govde = sql.Substring(i2 + 1);

        // ELSE ayirici: DIKKAT - UPDATE govdesinde "CASE WHEN .. ELSE .. END"
        // bulunabilir. Bu yuzden yalnizca INSERT INTO'dan ONCE gelen ELSE
        // ayirici sayilir (aksi halde sorgu yanlis bolunur ve kayit yazilmaz).
        string a = govde, b = null;
        var em = System.Text.RegularExpressions.Regex.Match(govde,
            @"\sELSE\s+(?=INSERT\s+INTO)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (em.Success)
        {
            a = govde.Substring(0, em.Index);
            b = govde.Substring(em.Index + em.Length);
        }

        using (var c = SqliteAc())
        {
            bool varMi;
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = CevirSqlite(kosul);
                SqliteParams(cmd, kv);
                using (var r = cmd.ExecuteReader()) varMi = r.Read();
            }
            string calistir = (varMi != degil) ? a : b;   // NOT EXISTS ise tersine
            if (string.IsNullOrEmpty(calistir)) return true;   // yapacak is yok
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = CevirSqlite(calistir);
                SqliteParams(cmd, kv);
                cmd.ExecuteNonQuery();
            }
        }
        return true;
    }

    static void SqliteParams(System.Data.SQLite.SQLiteCommand cmd, object[] kv)
    {
        for (int i = 0; i + 1 < kv.Length; i += 2)
        {
            object v = kv[i + 1] ?? (object)DBNull.Value;
            if (v is DateTime) v = ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss");
            if (v is bool) v = ((bool)v) ? 1 : 0;
            cmd.Parameters.AddWithValue((string)kv[i], v);
        }
    }

    public static bool Ok()
    {
        return Motor != DbMotor.Yok;
    }

    // kv: "@ad", deger, "@ad2", deger2 ...
    // YETKI KURALLARINI TEK ISLEMDE yazar. Eskiden "DELETE FROM Rules" ve ardindan tek tek INSERT
    // ayri komutlardi: arada ajan kurallari okursa engelli kullanicinin isi gecebiliyor, bir INSERT
    // basarisiz olursa kurallar sessizce kayboluyordu. Artik ya hepsi yazilir ya hicbir sey degismez.
    // Her kural: { tip, ad, engel (bool), kota (int) }
    public static bool KurallariYaz(System.Collections.Generic.IEnumerable<object[]> kurallar)
    {
        if (Motor == DbMotor.Yok) { Err = "Veritabani yok"; return false; }
        const string ekle = "INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES(@t,@a,@e,@k)";
        try
        {
            if (_motor == DbMotor.Sqlite)
            {
                using (var c = SqliteAc())
                using (var tx = c.BeginTransaction())
                {
                    using (var cmd = c.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = "DELETE FROM Rules"; cmd.ExecuteNonQuery(); }
                    foreach (var k in kurallar)
                        using (var cmd = c.CreateCommand())
                        {
                            cmd.Transaction = tx; cmd.CommandText = ekle;
                            SqliteParams(cmd, new object[] { "@t", k[0], "@a", k[1], "@e", (bool)k[2] ? 1 : 0, "@k", Convert.ToInt32(k[3]) });
                            cmd.ExecuteNonQuery();
                        }
                    tx.Commit();
                }
            }
            else
            {
                using (var c = new SqlConnection(ConnStr()))
                {
                    c.Open();
                    using (var tx = c.BeginTransaction())
                    {
                        using (var cmd = new SqlCommand("DELETE FROM Rules", c, tx)) cmd.ExecuteNonQuery();
                        foreach (var k in kurallar)
                            using (var cmd = new SqlCommand(ekle, c, tx))
                            {
                                AddParams(cmd, new object[] { "@t", k[0], "@a", k[1], "@e", (bool)k[2] ? 1 : 0, "@k", Convert.ToInt32(k[3]) });
                                cmd.ExecuteNonQuery();
                            }
                        tx.Commit();
                    }
                }
            }
            Err = null; return true;
        }
        catch (Exception ex) { Err = ex.Message; return false; }
    }

    public static bool Exec(string sql, params object[] kv)
    {
        if (Motor == DbMotor.Yok) { Err = "Veritabani yok"; return false; }
        try
        {
            if (_motor == DbMotor.Sqlite)
            {
                if (SqliteKosulluCalistir(sql, kv)) { Err = null; return true; }
                using (var c = SqliteAc())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = CevirSqlite(sql);
                    SqliteParams(cmd, kv);
                    cmd.ExecuteNonQuery();
                }
                Err = null; return true;
            }
            using (var c = new SqlConnection(ConnStr()))
            {
                c.Open();
                using (var cmd = new SqlCommand(sql, c)) { AddParams(cmd, kv); cmd.ExecuteNonQuery(); }
            }
            Err = null; return true;
        }
        catch (Exception ex) { Err = ex.Message; return false; }
    }

    public static DataTable Query(string sql, params object[] kv)
    {
        if (Motor == DbMotor.Yok) { Err = "Veritabani yok"; return null; }
        try
        {
            var dt = new DataTable();
            if (_motor == DbMotor.Sqlite)
            {
                using (var c = SqliteAc())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = CevirSqlite(sql);
                    SqliteParams(cmd, kv);
                    using (var da = new System.Data.SQLite.SQLiteDataAdapter(cmd)) da.Fill(dt);
                }
                Err = null; return dt;
            }
            using (var c = new SqlConnection(ConnStr()))
            {
                c.Open();
                using (var cmd = new SqlCommand(sql, c))
                {
                    AddParams(cmd, kv);
                    using (var da = new SqlDataAdapter(cmd)) da.Fill(dt);
                    Err = null; return dt;
                }
            }
        }
        catch (Exception ex) { Err = ex.Message; return null; }
    }

    public static object Scalar(string sql, params object[] kv)
    {
        if (Motor == DbMotor.Yok) { Err = "Veritabani yok"; return null; }
        try
        {
            if (_motor == DbMotor.Sqlite)
            {
                using (var c = SqliteAc())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = CevirSqlite(sql);
                    SqliteParams(cmd, kv);
                    Err = null; return cmd.ExecuteScalar();
                }
            }
            using (var c = new SqlConnection(ConnStr()))
            {
                c.Open();
                using (var cmd = new SqlCommand(sql, c)) { AddParams(cmd, kv); Err = null; return cmd.ExecuteScalar(); }
            }
        }
        catch (Exception ex) { Err = ex.Message; return null; }
    }

    static void AddParams(SqlCommand cmd, object[] kv)
    {
        for (int i = 0; i + 1 < kv.Length; i += 2)
            cmd.Parameters.AddWithValue((string)kv[i], kv[i + 1] ?? (object)DBNull.Value);
    }

    // Tablolar yoksa olustur (veritabaninin kendisi kurulumda olusturulur).
    // SQLite motorunda sema zaten SqliteHazirla() ile kurulur.
    public static bool EnsureSchema()
    {
        if (Motor == DbMotor.Sqlite) { try { SqliteHazirla(); return true; } catch { return false; } }
        if (Motor == DbMotor.Yok) return false;
        return Exec(@"
IF OBJECT_ID('dbo.Jobs','U') IS NULL CREATE TABLE dbo.Jobs(
  Id INT IDENTITY PRIMARY KEY, Tarih DATETIME NOT NULL, Kullanici NVARCHAR(100), Makine NVARCHAR(100),
  Belge NVARCHAR(400), Sayfa INT DEFAULT 0, Dosya NVARCHAR(200), Kagit NVARCHAR(50), KB INT DEFAULT 0,
  Durum NVARCHAR(100) DEFAULT 'OK');
IF OBJECT_ID('dbo.Printed','U') IS NULL CREATE TABLE dbo.Printed(
  Id INT IDENTITY PRIMARY KEY, Tarih DATETIME, Makine NVARCHAR(100), Dosya NVARCHAR(200),
  Yazici NVARCHAR(200), Durum NVARCHAR(200) DEFAULT 'OK');
IF OBJECT_ID('dbo.Printed','U') IS NOT NULL ALTER TABLE dbo.Printed ALTER COLUMN Durum NVARCHAR(200);
IF OBJECT_ID('dbo.Heartbeat','U') IS NULL CREATE TABLE dbo.Heartbeat(
  Makine NVARCHAR(100) PRIMARY KEY, SonGorulme DATETIME, Yazici NVARCHAR(200), IP NVARCHAR(50));
IF OBJECT_ID('dbo.ConnLog','U') IS NULL CREATE TABLE dbo.ConnLog(
  Id INT IDENTITY PRIMARY KEY, Tarih DATETIME, Olay NVARCHAR(500));
IF OBJECT_ID('dbo.Rules','U') IS NULL CREATE TABLE dbo.Rules(
  Tip NVARCHAR(10) NOT NULL, Ad NVARCHAR(100) NOT NULL, Engel BIT NOT NULL DEFAULT 0,
  Kota INT NOT NULL DEFAULT 0, CONSTRAINT PK_Rules PRIMARY KEY(Tip,Ad));
IF OBJECT_ID('dbo.PanelUsers','U') IS NULL CREATE TABLE dbo.PanelUsers(
  Kullanici NVARCHAR(100) PRIMARY KEY, SifreHash CHAR(64) NOT NULL, Rol NVARCHAR(20) DEFAULT 'admin');
IF OBJECT_ID('dbo.Alerts','U') IS NULL CREATE TABLE dbo.Alerts(
  Id INT IDENTITY PRIMARY KEY, Tarih DATETIME, Tur NVARCHAR(50), Mesaj NVARCHAR(500), Okundu BIT DEFAULT 0);
IF OBJECT_ID('dbo.ClientKeys','U') IS NULL CREATE TABLE dbo.ClientKeys(
  Makine NVARCHAR(100) PRIMARY KEY, AnahtarHash CHAR(64) NOT NULL, Olusturma DATETIME DEFAULT GETDATE());
IF COL_LENGTH('dbo.Heartbeat','KullaniciAdi') IS NULL ALTER TABLE dbo.Heartbeat ADD KullaniciAdi NVARCHAR(100) NULL;
IF COL_LENGTH('dbo.Heartbeat','OS') IS NULL ALTER TABLE dbo.Heartbeat ADD OS NVARCHAR(150) NULL;
IF OBJECT_ID('dbo.Costs','U') IS NULL CREATE TABLE dbo.Costs(
  Kagit NVARCHAR(50) PRIMARY KEY, Fiyat DECIMAL(10,4) NOT NULL DEFAULT 0);
IF OBJECT_ID('dbo.PrinterHealth','U') IS NULL CREATE TABLE dbo.PrinterHealth(
  Makine NVARCHAR(100) NOT NULL, Yazici NVARCHAR(150) NOT NULL, Durum NVARCHAR(50),
  Hata NVARCHAR(100), Kuyruk INT DEFAULT 0, Guncelleme DATETIME,
  CONSTRAINT PK_PrinterHealth PRIMARY KEY(Makine, Yazici));
IF OBJECT_ID('dbo.JobQueue','U') IS NULL CREATE TABLE dbo.JobQueue(
  Id INT IDENTITY PRIMARY KEY, Makine NVARCHAR(100), Dosya NVARCHAR(200), Yol NVARCHAR(300),
  BoyutKB INT DEFAULT 0, SikistirilmisKB INT DEFAULT 0, Olusturma DATETIME,
  Durum NVARCHAR(20) DEFAULT 'BEKLIYOR', Alinma DATETIME NULL);");
    }

    // ============================================================
    //  YAZICI SAGLIGI - DOSYA DEPOSU (MSSQL ZORUNLU DEGIL)
    //  C:\Print360\stats\printers.csv
    //    "makine","yazici","durum","hata","kuyruk","guncelleme"
    //  SQL varsa oraya da yazilir; yoksa panel bu dosyadan okur.
    // ============================================================
    public static readonly string YaziciCsv = @"C:\Print360\stats\printers.csv";
    static readonly object _yKilit = new object();

    public static void YaziciSagligiYaz(string makine, string yazici, string durum, string hata, int kuyruk)
    {
        try
        {
            lock (_yKilit)
            {
                var satirlar = new System.Collections.Generic.List<string[]>();
                foreach (var s in YaziciSagligiOku())
                    if (!(string.Equals(s[0], makine, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(s[1], yazici, StringComparison.OrdinalIgnoreCase)))
                        satirlar.Add(s);   // ayni makine+yazici kaydini degistir
                satirlar.Add(new[] { makine, yazici, durum, hata, kuyruk.ToString(),
                                     DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                var sb = new System.Text.StringBuilder();
                foreach (var s in satirlar)
                {
                    for (int i = 0; i < s.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append('"').Append((s[i] ?? "").Replace("\"", "\"\"")).Append('"');
                    }
                    sb.Append("\r\n");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(YaziciCsv));
                File.WriteAllText(YaziciCsv, sb.ToString(), System.Text.Encoding.UTF8);
            }
        }
        catch { }
    }

    // Donus: [makine, yazici, durum, hata, kuyruk, guncelleme]
    public static System.Collections.Generic.List<string[]> YaziciSagligiOku()
    {
        var liste = new System.Collections.Generic.List<string[]>();
        try
        {
            if (!File.Exists(YaziciCsv)) return liste;
            foreach (var ln in File.ReadAllLines(YaziciCsv))
            {
                if (ln.Trim().Length == 0) continue;
                var f = CsvAyir(ln);
                if (f.Length >= 6) liste.Add(f);
            }
        }
        catch { }
        return liste;
    }

    static string[] CsvAyir(string line)
    {
        var f = new System.Collections.Generic.List<string>();
        var cur = new System.Text.StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') q = false;
                else cur.Append(c);
            }
            else
            {
                if (c == '"') q = true;
                else if (c == ',') { f.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(c);
            }
        }
        f.Add(cur.ToString());
        return f.ToArray();
    }

    // ---- Panelden MSSQL aktiflestirme ----
    // Kurulumda SQL secilmediyse (CSV modu) yonetici panelden buradan acabilir:
    // veritabanini olusturur, db.ini'yi gunceller, semayi kurar ve onbellegi tazeler.
    public static bool SqlKur(string server, string kullanici, string sifre, out string mesaj)
    {
        mesaj = "";
        if (string.IsNullOrWhiteSpace(server)) { mesaj = "SQL sunucusu bos olamaz."; return false; }
        try
        {
            // 1) master'a baglan ve veritabanini olustur (yoksa)
            string master = BaglantiDizesi(server, "master", kullanici, sifre, 8);
            using (var c = new SqlConnection(master))
            {
                c.Open();
                using (var cmd = new SqlCommand("IF DB_ID('Print360') IS NULL CREATE DATABASE Print360", c))
                    cmd.ExecuteNonQuery();
            }
            // 2) db.ini'yi guncelle (diger ayarlar korunur)
            IniGuncelle(server, kullanici, sifre);
            // 3) onbellegi tazele ve semayi kur (motor yeniden secilsin: SQLite -> MSSQL)
            MotorSifirla();
            ConnStr();
            if (!EnsureSchema()) { mesaj = "Tablolar olusturulamadi: " + Err; return false; }
            mesaj = "Veritabani hazir: Print360 @ " + server + " (tablolar kuruldu)";
            Err = null;
            return true;
        }
        catch (Exception ex) { Err = ex.Message; mesaj = ex.Message; return false; }
    }

    // db.ini icindeki SQL satirlarini gunceller, digerlerine dokunmaz.
    static void IniGuncelle(string server, string kullanici, string sifre)
    {
        string f = @"C:\Print360\db.ini";
        var cikti = new System.Collections.Generic.List<string>();
        bool vS = false, vD = false, vU = false, vP = false;
        if (File.Exists(f))
            foreach (var l in File.ReadAllLines(f))
            {
                var p = l.Split(new[] { '=' }, 2);
                if (p.Length == 2)
                {
                    var k = p[0].Trim().ToLowerInvariant();
                    if (k == "server") { cikti.Add("Server=" + server); vS = true; continue; }
                    if (k == "database") { cikti.Add("Database=Print360"); vD = true; continue; }
                    if (k == "user") { cikti.Add("User=" + kullanici); vU = true; continue; }
                    if (k == "password") { cikti.Add("Password=" + sifre); vP = true; continue; }
                }
                cikti.Add(l);
            }
        if (!vS) cikti.Insert(0, "Server=" + server);
        if (!vD) cikti.Add("Database=Print360");
        if (!vU) cikti.Add("User=" + kullanici);
        if (!vP) cikti.Add("Password=" + sifre);
        File.WriteAllLines(f, cikti.ToArray());
    }

    // ============================================================
    //  UYARILAR - DOSYA DEPOSU (MSSQL ZORUNLU DEGIL)
    //  C:\Print360\stats\alerts.csv
    //    "tarih","tur","mesaj","okundu"
    //  SQL varsa oraya DA yazilir; yoksa panel bu dosyadan okur.
    //  En yeni 500 kayit tutulur.
    // ============================================================
    public static string UyariCsv = @"C:\Print360\stats\alerts.csv";
    const int UYARI_LIMIT = 500;
    static readonly object _uKilit = new object();

    // MSSQL sutunlari sinirli (NVARCHAR(n)); uzun deger INSERT'i "String or binary data would be
    // truncated" hatasiyla TUMDEN dusuruyordu: kayit da uyari da sessizce kayboluyordu.
    // Deger sutuna sigacak kadar kirpilir (SQLite'ta da ayni davranis olsun diye her motorda).
    public static string Kirp(string s, int enFazla)
    {
        return s == null || s.Length <= enFazla ? s : s.Substring(0, enFazla);
    }

    // Istemcinin "basildi" bildirimi: "tarih","makine","dosya","yazici","durum" (Printed tablosu)
    public static void BildirimAlanlariniKirp(string[] f)
    {
        if (f.Length > 1) f[1] = Kirp(f[1], 100);
        if (f.Length > 2) f[2] = Kirp(f[2], 200);
        if (f.Length > 3) f[3] = Kirp(f[3], 200);
        if (f.Length > 4) f[4] = Kirp(f[4], 200);
    }

    public static void Alert(string tur, string mesaj)
    {
        // 1) SQL (varsa)
        Exec("INSERT INTO Alerts(Tarih,Tur,Mesaj,Okundu) VALUES(GETDATE(),@t,@m,0)", "@t", Kirp(tur, 50), "@m", Kirp(mesaj, 500));
        // 2) Dosya (her zaman) - SQL yoksa panel buradan okur
        try
        {
            lock (_uKilit)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UyariCsv));
                File.AppendAllText(UyariCsv,
                    CsvSatir(new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), tur, mesaj, "0" }),
                    System.Text.Encoding.UTF8);
                UyarilariKirp();
            }
        }
        catch { }
    }

    // Donus (en yeni once): [tarih, tur, mesaj, okundu]
    public static System.Collections.Generic.List<string[]> UyarilariOku(int adet = 200)
    {
        var liste = new System.Collections.Generic.List<string[]>();
        try
        {
            if (!File.Exists(UyariCsv)) return liste;
            string[] tum;
            lock (_uKilit) tum = File.ReadAllLines(UyariCsv);
            for (int i = tum.Length - 1; i >= 0 && liste.Count < adet; i--)
            {
                if (tum[i].Trim().Length == 0) continue;
                var f = CsvAyir(tum[i]);
                if (f.Length >= 4) liste.Add(f);
            }
        }
        catch { }
        return liste;
    }

    public static int OkunmamisUyari()
    {
        int n = 0;
        foreach (var u in UyarilariOku(UYARI_LIMIT)) if (u[3] != "1") n++;
        return n;
    }

    public static void UyarilariOkunduIsaretle()
    {
        try
        {
            lock (_uKilit)
            {
                if (!File.Exists(UyariCsv)) return;
                var sb = new System.Text.StringBuilder();
                foreach (var ln in File.ReadAllLines(UyariCsv))
                {
                    if (ln.Trim().Length == 0) continue;
                    var f = CsvAyir(ln);
                    if (f.Length < 4) continue;
                    sb.Append(CsvSatir(new[] { f[0], f[1], f[2], "1" }));
                }
                File.WriteAllText(UyariCsv, sb.ToString(), System.Text.Encoding.UTF8);
            }
        }
        catch { }
    }

    // Dosya sismesin: en yeni UYARI_LIMIT kayit kalsin
    static void UyarilariKirp()
    {
        try
        {
            var tum = File.ReadAllLines(UyariCsv);
            if (tum.Length <= UYARI_LIMIT + 100) return;
            var sb = new System.Text.StringBuilder();
            for (int i = tum.Length - UYARI_LIMIT; i < tum.Length; i++)
                if (tum[i].Trim().Length > 0) sb.AppendLine(tum[i]);
            File.WriteAllText(UyariCsv, sb.ToString(), System.Text.Encoding.UTF8);
        }
        catch { }
    }

    static string CsvSatir(string[] alanlar)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < alanlar.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append('"').Append((alanlar[i] ?? "").Replace("\"", "\"\"")).Append('"');
        }
        sb.Append("\r\n");
        return sb.ToString();
    }
}

// =====================================================================
//  KUYRUK DURUMU  (ServerAgent, Dashboard ve Panel ORTAK kullanir)
//
//  "Gonderildi" tek kelimesi UC farkli durumu gizliyordu:
//     a) is kuyruga yazildi, istemci HIC ALMADI   (dosya hala queue\<makine>\ icinde)
//     b) istemci aldi ama basamadi / onay gelmedi
//     c) (onay gelince "Basildi")
//  (a) durumunda cikti ASLA alinmaz; ama panelde (b) ile ayni gorunuyordu.
//  Sahada bir is yanlis makinenin kuyruguna yazildiginda saatlerce
//  "Gonderildi" gorundu. Artik dosya kuyrukta duruyorsa bu ACIKCA soylenir.
// =====================================================================
static class Kuyruk
{
    // (const degil: testler gecici bir klasoru gosterebilsin)
    public static string Kok = @"C:\Print360\queue";
    // Kalp atisi kaynagi. Uretimde veritabani + heartbeat.csv; testte sahte.
    public static Func<string, DateTime> KalpAtisiKaynagi = VeritabanindanOku;
    public static void OnbellegiTemizle() { lock (_hb) _hb.Clear(); }
    public const int CevrimiciDakika = 3;     // kalp atisi bu kadar dakikadan eskiyse cevrimdisi

    // KUYRUK SURE SINIRI (db.ini KuyrukSaat=, varsayilan 7 gun). Bu sureden
    // uzun bekleyen is artik TESLIM EDILMEZ: haftalar sonra yeniden baglanan
    // bir makinede eski (belki gizli) belgelerin birden yazicidan cikmasi
    // hem sasirtici hem risklidir. Dosya silinmez, ayri klasore alinir.
    public static int SureSaat = 168;
    public static string SuresiDolanKok = @"C:\Print360\queue-suresi-dolan";

    // ZEHIRLI IS KARANTINASI. Bir is ust uste bu kadar kez verilip hic
    // onaylanmadiysa (sebep ne olursa olsun: bozuk dosya, ad uyusmazligi,
    // istemcide yazilamayan yol...) kuyrugun BASINI TIKAR ve arkasindaki
    // butun isler bekler - "ilk cikti geliyor, devami gelmiyor". Sebebi
    // bilinmeyen gelecekteki hatalara karsi genel sigorta: is kenara alinir,
    // kuyruk akmaya devam eder, yonetici uyarilir.
    //
    // ESIK IKI KOSULLUDUR: en az 8 deneme VE ilk denemeden beri en az 3 dakika.
    // Yalnizca sayiya bakmak, dengesiz bir agda (indirme birkac kez yarida
    // kesilir) saglam bir isi haksiz yere karantinaya alirdi.
    public const int EnFazlaVerme = 8;
    public const int EnAzDakika = 3;
    public static Func<DateTime> Simdi = delegate { return DateTime.Now; };   // testte degistirilir
    static readonly System.Collections.Generic.Dictionary<string, long[]> _verilme =
        new System.Collections.Generic.Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);

    // Isi vermeden once cagrilir. true donerse is KARANTINAYA alinmistir; atlanir.
    public static bool SorunluysaAyir(string tamYol, out string karantinaYolu)
    {
        karantinaYolu = null;
        long n; double dakika;
        lock (_verilme)
        {
            long[] k;   // [0]=verilme sayisi  [1]=ilk verilme (ticks)
            if (!_verilme.TryGetValue(tamYol, out k)) { k = new long[] { 0, Simdi().Ticks }; _verilme[tamYol] = k; }
            k[0]++;
            n = k[0];
            dakika = (Simdi() - new DateTime(k[1])).TotalMinutes;
        }
        if (n <= EnFazlaVerme || dakika < EnAzDakika) return false;
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(tamYol), KarantinaKlasoru);
            Directory.CreateDirectory(dir);
            karantinaYolu = Path.Combine(dir, Path.GetFileName(tamYol));
            if (File.Exists(karantinaYolu)) File.Delete(karantinaYolu);
            File.Move(tamYol, karantinaYolu);
            lock (_verilme) _verilme.Remove(tamYol);
            AnligiBoz();
            return true;
        }
        catch { karantinaYolu = null; return false; }   // tasinamadiysa vermeye devam et
    }

    public static void OnaylandiSay(string tamYol) { lock (_verilme) _verilme.Remove(tamYol); }

    // Suresi dolan isleri ayri klasore alir; tasinanlarin "makine | dosya" listesini doner.
    public static System.Collections.Generic.List<string> SuresiDolanlariAyir()
    {
        var sonuc = new System.Collections.Generic.List<string>();
        try
        {
            if (!Directory.Exists(Kok)) return sonuc;
            foreach (var d in Directory.GetDirectories(Kok))
            {
                string makine = Path.GetFileName(d);
                foreach (var f in new DirectoryInfo(d).GetFiles("*.gz"))
                {
                    if ((DateTime.Now - f.CreationTime).TotalHours < SureSaat) continue;
                    try
                    {
                        string hedef = Path.Combine(SuresiDolanKok, makine);
                        Directory.CreateDirectory(hedef);
                        string y = Path.Combine(hedef, f.Name);
                        if (File.Exists(y)) File.Delete(y);
                        File.Move(f.FullName, y);
                        sonuc.Add(makine + " | " + f.Name.Replace(".gz", ""));
                    }
                    catch { }
                }
            }
        }
        catch { }
        if (sonuc.Count > 0) AnligiBoz();
        return sonuc;
    }

    public static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        // ".." kuyruk klasorunun DISINI gosterirdi; CON/NUL gibi adlar Windows'ta dosya olamaz.
        if (s.Trim('.', ' ').Length == 0) return "_";
        string u = s.Split('.')[0].ToUpperInvariant();
        if (u == "CON" || u == "PRN" || u == "AUX" || u == "NUL"
            || (u.Length == 4 && (u.StartsWith("COM") || u.StartsWith("LPT")) && char.IsDigit(u[3]))) return "_" + s;
        return s;
    }

    // Istemciden gelen makine adi: bos, asiri uzun ya da denetim karakterli olamaz.
    public static bool MakineAdiGecerli(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 64) return false;
        foreach (char c in s) if (c < 32) return false;
        return true;
    }

    // Is hala kuyrukta mi? Evetse kac dakikadir bekledigini verir.
    public static bool Bekliyor(string makine, string dosya, out int dakika)
    {
        dakika = 0;
        try
        {
            if (string.IsNullOrEmpty(makine) || string.IsNullOrEmpty(dosya)) return false;
            var fi = new FileInfo(Path.Combine(Path.Combine(Kok, Sanitize(makine)), dosya + ".gz"));
            if (!fi.Exists) return false;
            dakika = (int)Math.Max(0, (DateTime.Now - fi.CreationTime).TotalMinutes);
            return true;
        }
        catch { return false; }
    }

    // Makinenin son kalp atisi (30 sn onbellekli; tablo satiri basina sorgu atilmasin).
    static readonly System.Collections.Generic.Dictionary<string, DateTime[]> _hb =
        new System.Collections.Generic.Dictionary<string, DateTime[]>(StringComparer.OrdinalIgnoreCase);

    public static DateTime SonGorulme(string makine)
    {
        if (string.IsNullOrEmpty(makine)) return DateTime.MinValue;
        lock (_hb)
        {
            DateTime[] k;
            if (_hb.TryGetValue(makine, out k) && (DateTime.Now - k[1]).TotalSeconds < 30) return k[0];
        }
        DateTime son = DateTime.MinValue;
        try { son = KalpAtisiKaynagi(makine); } catch { }
        lock (_hb) _hb[makine] = new[] { son, DateTime.Now };
        return son;
    }

    static DateTime VeritabanindanOku(string makine)
    {
        DateTime son = DateTime.MinValue;
        try
        {
            object o = Db.Scalar("SELECT MAX(SonGorulme) FROM Heartbeat WHERE Makine=@m", "@m", makine);
            if (o != null && o != DBNull.Value) DateTime.TryParse(Convert.ToString(o), out son);
            if (son == DateTime.MinValue)
            {
                string hb = @"C:\Print360\stats\heartbeat.csv";
                if (File.Exists(hb))
                    foreach (var ln in File.ReadAllLines(hb))
                    {
                        var f = ln.Replace("\"", "").Split(',');
                        if (f.Length < 2 || !f[0].Trim().Equals(makine, StringComparison.OrdinalIgnoreCase)) continue;
                        DateTime t;
                        if (DateTime.TryParseExact(f[1].Trim(), "yyyy-MM-dd HH:mm:ss",
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.None, out t) && t > son) son = t;
                    }
            }
        }
        catch { }
        return son;
    }

    public static bool Cevrimici(string makine)
    {
        return SonGorulme(makine) > DateTime.Now.AddMinutes(-CevrimiciDakika);
    }

    // Panelde gosterilecek durum. Is kuyrukta degilse null doner.
    // ------------------------------------------------------------------
    // ANLIK GORUNTU. Panel tablolari ve CSV disa aktarimi HER SATIR icin uc
    // dosya kontrolu yapiyordu (kok, karantina, suresi dolan). Yillarin
    // gecmisini iceren bir raporda bu on binlerce disk erisimi demekti.
    // Kuyrugun tamami tek taramada okunur ve kisa sure tutulur; kuyrugu
    // degistiren her islem (karantina, sure, geri alma, tasima) goruntuyu bozar.
    // ------------------------------------------------------------------
    public static int AnlikSureMs = 3000;          // testler 0 yapar (her cagri taze)
    static readonly object _anlikKilit = new object();
    static System.Collections.Generic.Dictionary<string, object[]> _anlik;   // "makine|dosya" -> [tur, olusturma]
    static DateTime _anlikZaman;

    public static void AnligiBoz() { lock (_anlikKilit) _anlik = null; }

    static System.Collections.Generic.Dictionary<string, object[]> Anlik()
    {
        lock (_anlikKilit)
        {
            if (_anlik != null && (DateTime.Now - _anlikZaman).TotalMilliseconds < AnlikSureMs) return _anlik;
            var d = new System.Collections.Generic.Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string> tara = (klasor, makine, tur) =>
            {
                try
                {
                    if (!Directory.Exists(klasor)) return;
                    foreach (var f in new DirectoryInfo(klasor).GetFiles("*.gz"))
                        d[makine + "|" + f.Name.Substring(0, f.Name.Length - 3)] = new object[] { tur, f.CreationTime };
                }
                catch { }
            };
            try
            {
                if (Directory.Exists(Kok))
                    foreach (var m in Directory.GetDirectories(Kok))
                    {
                        string ad = Path.GetFileName(m);
                        tara(m, ad, "kok");
                        tara(Path.Combine(m, KarantinaKlasoru), ad, "karantina");
                    }
                if (Directory.Exists(SuresiDolanKok))
                    foreach (var m in Directory.GetDirectories(SuresiDolanKok))
                        tara(m, Path.GetFileName(m), "suresi-dolan");
            }
            catch { }
            _anlik = d; _anlikZaman = DateTime.Now;
            return d;
        }
    }

    public const string KarantinaKlasoru = "_sorunlu";

    // Panelde gosterilecek durum. Is hicbir yerde yoksa (istemci aldi) null doner.
    // KARANTINA ve SURESI DOLAN isler de burada tanimlanir: aksi halde kuyruk
    // kokunde olmadiklari icin panelde "Teslim edildi" gorunurlerdi - oysa
    // HIC teslim edilmediler.
    public static string DurumMetni(string makine, string dosya)
    {
        if (string.IsNullOrEmpty(makine) || string.IsNullOrEmpty(dosya)) return null;
        object[] k;
        if (!Anlik().TryGetValue(Sanitize(makine) + "|" + dosya, out k)) return null;
        string tur = (string)k[0];
        if (tur == "karantina")
            return "KARANTINADA - teslim edilemedi (panel > Kuyruk'tan yeniden gonderilebilir)";
        if (tur == "suresi-dolan")
            return "SURESI DOLDU - teslim edilmedi (panel > Kuyruk'tan yeniden gonderilebilir)";
        int dk = (int)Math.Max(0, (DateTime.Now - (DateTime)k[1]).TotalMinutes);
        string sure = dk < 1 ? "az once" : dk < 60 ? dk + " dk" : (dk / 60) + " sa " + (dk % 60) + " dk";
        if (Cevrimici(makine)) return "Kuyrukta (" + sure + ")";
        DateTime son = SonGorulme(makine);
        return "BEKLIYOR (" + sure + ") - " + makine
             + (son == DateTime.MinValue ? " sunucuya HIC baglanmadi" : " cevrimdisi, son: " + son.ToString("dd.MM HH:mm"));
    }

    // ------------------------------------------------------------------
    // KULLANICI DEGISIMINDE BEKLEYEN ISLERI TASI
    // Yanlis (eski) makinenin kuyrugunda kalan isleri kullanicinin SIMDI bagli
    // oldugu makineye tasir. Yalnizca BU kullanicinin ve son 24 saatin isleri:
    // baskasinin isine dokunulmaz, gunler onceki belge de surpriz sekilde
    // yazicidan cikmaz. Ad: yyyyMMdd_HHmmss_fff_<kullanici>[__TUR][~belge].pdf.gz
    // ------------------------------------------------------------------
    public static int KullaniciIsleriniTasi(string eskiMakine, string yeniMakine, string kullanici)
    {
        string kaynak = Path.Combine(Kok, Sanitize(eskiMakine));
        if (!Directory.Exists(kaynak) || string.IsNullOrEmpty(kullanici)) return 0;
        string hedef = Path.Combine(Kok, Sanitize(yeniMakine));
        int tasinan = 0;
        foreach (var f in new DirectoryInfo(kaynak).GetFiles("*.gz"))
        {
            if (f.CreationTime < DateTime.Now.AddHours(-24)) continue;
            string[] b = f.Name.Split(new[] { '_' }, 4);          // tarih, saat, ms, kalan
            if (b.Length < 4) continue;
            string kalan = b[3];
            bool benim = kalan.StartsWith(kullanici + "__", StringComparison.OrdinalIgnoreCase)
                      || kalan.StartsWith(kullanici + "~",  StringComparison.OrdinalIgnoreCase)
                      || kalan.StartsWith(kullanici + ".",  StringComparison.OrdinalIgnoreCase);
            if (!benim) continue;
            try
            {
                Directory.CreateDirectory(hedef);
                string yeniYol = Path.Combine(hedef, f.Name);
                if (File.Exists(yeniYol)) continue;
                File.Move(f.FullName, yeniYol);
                tasinan++;
            }
            catch { }
        }
        if (tasinan > 0) AnligiBoz();
        return tasinan;
    }

    // ------------------------------------------------------------------
    // AYRILAN ISLER: karantina + suresi dolan. Panelde listelenir ve
    // "yeniden kuyruga al" ile geri gonderilebilir. Eskiden yalnizca gunluge
    // yaziliyordu; uyariyi kacirildiginda is fiilen kayboluyordu.
    // ------------------------------------------------------------------
    public class AyrilanIs
    {
        public string Tur;      // "karantina" | "suresi-dolan"
        public string Makine;
        public string Dosya;    // .gz OLMADAN
        public DateTime Tarih;  // is ilk olustugunda
        public long Bayt;
    }

    public static System.Collections.Generic.List<AyrilanIs> Ayrilanlar()
    {
        var l = new System.Collections.Generic.List<AyrilanIs>();
        try
        {
            if (Directory.Exists(Kok))
                foreach (var d in Directory.GetDirectories(Kok))
                {
                    string k = Path.Combine(d, KarantinaKlasoru);
                    if (!Directory.Exists(k)) continue;
                    foreach (var f in new DirectoryInfo(k).GetFiles("*.gz"))
                        l.Add(new AyrilanIs { Tur = "karantina", Makine = Path.GetFileName(d),
                                              Dosya = f.Name.Substring(0, f.Name.Length - 3), Tarih = f.CreationTime, Bayt = f.Length });
                }
            if (Directory.Exists(SuresiDolanKok))
                foreach (var d in Directory.GetDirectories(SuresiDolanKok))
                    foreach (var f in new DirectoryInfo(d).GetFiles("*.gz"))
                        l.Add(new AyrilanIs { Tur = "suresi-dolan", Makine = Path.GetFileName(d),
                                              Dosya = f.Name.Substring(0, f.Name.Length - 3), Tarih = f.CreationTime, Bayt = f.Length });
        }
        catch { }
        l.Sort((a, b) => b.Tarih.CompareTo(a.Tarih));
        return l;
    }

    // Ayrilan isi kuyruga GERI koyar. Olusturma zamani SIMDI yapilir: aksi halde
    // suresi dolan is bir dakika sonra yeniden suresi dolmus sayilirdi. Deneme
    // sayaci da sifirlanir. Adlar yol gecisine karsi temizlenir.
    public static bool GeriAl(string tur, string makine, string dosya, out string hata)
    {
        hata = null;
        try
        {
            string m = Sanitize(Path.GetFileName(makine ?? ""));
            string ad = Path.GetFileName(dosya ?? "");
            if (m.Length == 0 || ad.Length == 0 || m == "." || m == "..") { hata = "gecersiz ad"; return false; }
            if (!ad.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) ad += ".gz";
            string kaynak = tur == "karantina"
                ? Path.Combine(Path.Combine(Path.Combine(Kok, m), KarantinaKlasoru), ad)
                : tur == "suresi-dolan" ? Path.Combine(Path.Combine(SuresiDolanKok, m), ad) : null;
            if (kaynak == null) { hata = "gecersiz tur"; return false; }
            if (!File.Exists(kaynak)) { hata = "dosya bulunamadi"; return false; }
            string hedefDir = Path.Combine(Kok, m);
            Directory.CreateDirectory(hedefDir);
            string hedef = Path.Combine(hedefDir, ad);
            if (File.Exists(hedef)) { hata = "ayni adli is zaten kuyrukta"; return false; }
            File.Move(kaynak, hedef);
            File.SetCreationTime(hedef, DateTime.Now);
            lock (_verilme) _verilme.Remove(hedef);
            AnligiBoz();
            return true;
        }
        catch (Exception ex) { hata = ex.Message; return false; }
    }

    // ------------------------------------------------------------------
    // BILGISAYAR ADI DEGISTI: eski adin kuyrugundaki TUM isler (makine ayni,
    // yalnizca adi degisti; hangi kullanicinin oldugu fark etmez) yeni ada
    // tasinir. Eskiden bu isler eski adin klasorunde sonsuza kadar kaliyordu.
    // ------------------------------------------------------------------
    public static int MakineAdiDegisti(string eskiAd, string yeniAd)
    {
        if (string.IsNullOrEmpty(eskiAd) || string.IsNullOrEmpty(yeniAd)) return 0;
        string kaynak = Path.Combine(Kok, Sanitize(eskiAd)), hedef = Path.Combine(Kok, Sanitize(yeniAd));
        if (!Directory.Exists(kaynak) || string.Equals(kaynak, hedef, StringComparison.OrdinalIgnoreCase)) return 0;
        int n = 0;
        foreach (var f in new DirectoryInfo(kaynak).GetFiles("*.gz"))
        {
            try
            {
                Directory.CreateDirectory(hedef);
                string y = Path.Combine(hedef, f.Name);
                if (File.Exists(y)) continue;
                File.Move(f.FullName, y);
                n++;
            }
            catch { }
        }
        if (n > 0) AnligiBoz();
        return n;
    }
}

// ------------------------------------------------------------------
// KIMLIK DEFTERI: kurulum kimligi (iid) -> kayitli bilgisayar adi.
// Ayni kimlik BASKA bir adla gelirse iki ihtimal vardir:
//   a) bilgisayarin ADI DEGISTI  -> eski ad bir daha gorunmez
//   b) iki makine ayni kimligi tasiyor (disk klonu + ayni BIOS UUID) -> iki
//      ad SIRAYLA gelmeye devam eder.
// Karar "eski ad son bir kac dakikada gorulmus mu" sorusuyla VERILMEZ: hizli
// bir yeniden baslatmada (ad degisikligi genelde yeniden baslatma ister) eski
// adin son kalp atisi 3 dakikadan yeni olabilir ve ad degisikligi yanlislikla
// "cakisma" sayilirdi. Bunun yerine yeni ad GOZLEMLENIR: Bekleme suresi
// boyunca eski ad bir daha gelmezse ad degismistir; gelirse ikisi de canlidir.
// Cakismada isler TASINMAZ: aksi halde iki makine her kalp atisinda isleri
// birbirinin kuyruguna tasirdi. Defter dosyada tutulur (panel yeniden
// baslasa da ad degisikligi taninsin).
// ------------------------------------------------------------------
class KimlikDefteri
{
    readonly object kilit = new object();
    readonly System.Collections.Generic.Dictionary<string, string> defter =
        new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    // iid -> [aday ad, ilk gorulme (ticks)]
    readonly System.Collections.Generic.Dictionary<string, string[]> aday =
        new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
    readonly string dosya;
    bool yuklendi;
    public TimeSpan Bekleme = TimeSpan.FromMinutes(3);

    public KimlikDefteri(string dosya) { this.dosya = dosya; }

    // Sonuc: "yeni" | "ayni" | "gozleniyor" | "ad-degisti" | "cakisma".
    // eskiAd: ad-degisti/cakisma'da kayitli (onceki) ad.
    public string Gorus(string iid, string makine, DateTime simdi, out string eskiAd)
    {
        eskiAd = null;
        if (string.IsNullOrEmpty(iid) || string.IsNullOrEmpty(makine)) return "ayni";
        lock (kilit)
        {
            Yukle();
            string kayitli;
            if (!defter.TryGetValue(iid, out kayitli)) { defter[iid] = makine; Kaydet(); return "yeni"; }
            string[] a;
            bool adayVar = aday.TryGetValue(iid, out a);

            if (string.Equals(kayitli, makine, StringComparison.OrdinalIgnoreCase))
            {
                // Kayitli ad yeniden geldi. Bu arada BASKA bir ad goruldu ise
                // ikisi de canli: ayni kimlik iki makinede.
                if (adayVar)
                {
                    aday.Remove(iid);
                    eskiAd = a[0];
                    return "cakisma";
                }
                return "ayni";
            }

            if (!adayVar || !string.Equals(a[0], makine, StringComparison.OrdinalIgnoreCase))
            {
                aday[iid] = new[] { makine, simdi.Ticks.ToString() };
                return "gozleniyor";
            }
            if (simdi - new DateTime(long.Parse(a[1])) < Bekleme) return "gozleniyor";
            aday.Remove(iid);
            eskiAd = kayitli;
            defter[iid] = makine; Kaydet();
            return "ad-degisti";
        }
    }

    void Yukle()
    {
        if (yuklendi) return;
        yuklendi = true;
        try
        {
            if (!File.Exists(dosya)) return;
            foreach (var l in File.ReadAllLines(dosya))
            {
                int v = l.IndexOf(',');
                if (v > 0) defter[l.Substring(0, v).Trim()] = l.Substring(v + 1).Trim();
            }
        }
        catch { }
    }

    void Kaydet()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in defter) sb.Append(kv.Key).Append(',').Append(kv.Value).Append("\r\n");
            Directory.CreateDirectory(Path.GetDirectoryName(dosya));
            File.WriteAllText(dosya, sb.ToString());
        }
        catch { }
    }
}
