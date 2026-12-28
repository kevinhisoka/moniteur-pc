using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using LibreHardwareMonitor.Hardware;

[assembly: AssemblyTitle("Moniteur PC")]
[assembly: AssemblyProduct("Moniteur PC")]
[assembly: AssemblyVersion("1.0.0.0")]

// Une valeur null signifie « mesure indisponible » ; elle s'affiche « — ».
class Mesure
{
    public string Nom;
    public double? Charge;
    public double? Temp;
    public string Texte;
    public bool Approx; // zone thermique de Windows, pas la puce elle-même
    public int Chaud, Critique;
    public Mesure Copie() { return (Mesure)MemberwiseClone(); }
}

// Lecture précise par LibreHardwareMonitor. Demande le pilote PawnIO et les droits admin.
class CapteurPrecis
{
    readonly Computer pc = new Computer { IsCpuEnabled = true, IsMemoryEnabled = true };
    public double? Cpu, Ram;

    public CapteurPrecis() { pc.Open(); }
    public void Fermer() { pc.Close(); }

    public void Lire()
    {
        Cpu = Ram = null;
        bool puce = false; // Cpu contient la température de la puce entière, pas celle d'un cœur
        foreach (IHardware h in pc.Hardware)
        {
            h.Update();
            foreach (ISensor c in h.Sensors)
            {
                if (c.SensorType != SensorType.Temperature || !(c.Value > 0)) continue;
                if (h.HardwareType == HardwareType.Memory)
                {
                    // Les limites de la barrette sont aussi exposées comme des températures.
                    if (c.Name.StartsWith("DIMM #") && !(Ram >= c.Value)) Ram = c.Value;
                }
                else if (h.HardwareType == HardwareType.Cpu && !puce && !c.Name.Contains("Distance"))
                {
                    puce = c.Name == "CPU Package" || c.Name.StartsWith("Core (T"); // Intel, puis AMD
                    if (puce || !(Cpu >= c.Value)) Cpu = c.Value;
                }
            }
        }
    }

    static readonly Dictionary<string, Assembly> chargees = new Dictionary<string, Assembly>();

    // Les DLL sont rangées dans l'exe ; une DLL chargée deux fois donnerait des types incompatibles.
    public static Assembly Resoudre(object source, ResolveEventArgs e)
    {
        string nom = new AssemblyName(e.Name).Name + ".dll";
        lock (chargees)
        {
            Assembly a;
            if (chargees.TryGetValue(nom, out a)) return a;
            using (Stream f = Assembly.GetExecutingAssembly().GetManifestResourceStream(nom))
            {
                if (f == null) return null;
                byte[] o = new byte[f.Length];
                f.Read(o, 0, o.Length);
                return chargees[nom] = Assembly.Load(o);
            }
        }
    }
}

class Capteurs
{
    public readonly Mesure Cpu = new Mesure { Nom = "CPU", Chaud = 85, Critique = 95 };
    public readonly Mesure Gpu = new Mesure { Nom = "GPU NVIDIA", Chaud = 78, Critique = 87 };
    public readonly Mesure GpuIntegre = new Mesure { Nom = "GPU intégré", Chaud = 85, Critique = 95 };
    public readonly Mesure Ram = new Mesure { Nom = "RAM", Chaud = 70, Critique = 85 };
    public readonly Mesure Ssd = new Mesure { Nom = "SSD", Chaud = 70, Critique = 80 };

    long idle0, total0, dIdle0, dTemps0;
    IntPtr adl, nvGpu;
    bool adlAbsent, nvAbsent, integreVu;
    // shortcut: seul le disque 0 est lu, à étendre si le PC a plusieurs disques
    readonly SafeFileHandle disque = CreateFile(@"\\.\PhysicalDrive0", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

    // La ligne du GPU intégré n'existe que si le PC en a un.
    public Mesure[] Toutes
    {
        get
        {
            return integreVu
                ? new[] { Cpu.Copie(), GpuIntegre.Copie(), Gpu.Copie(), Ram.Copie(), Ssd.Copie() }
                : new[] { Cpu.Copie(), Gpu.Copie(), Ram.Copie(), Ssd.Copie() };
        }
    }

    public void Lire()
    {
        LireCpu();
        LireGpu();
        LireRam();
        LireSsd();
    }

    void LireCpu()
    {
        long idle, noyau, user;
        Cpu.Charge = null;
        if (GetSystemTimes(out idle, out noyau, out user))
        {
            long total = noyau + user; // le temps noyau inclut déjà le temps inactif
            Cpu.Charge = Pourcent(idle - idle0, total - total0);
            idle0 = idle;
            total0 = total;
        }
        LireAmd();
        tempRam = null;
        if (essaisPrecis > 0 && Widget.Admin) LirePrecis();
        Cpu.Approx = Cpu.Temp == null;
        if (Cpu.Approx) Cpu.Temp = TempWindows();
    }

    const int ESSAIS = 15; // la détection des barrettes peut prendre une dizaine de secondes
    object precis;
    int essaisPrecis = ESSAIS;
    double? tempRam;

    // Méthode à part : la bibliothèque n'est chargée que si on arrive ici.
    [MethodImpl(MethodImplOptions.NoInlining)]
    void LirePrecis()
    {
        try
        {
            if (precis == null) precis = new CapteurPrecis();
            CapteurPrecis p = (CapteurPrecis)precis;
            p.Lire();
            tempRam = p.Ram;
            bool utile = p.Ram != null || (Cpu.Temp == null && p.Cpu != null);
            if (Cpu.Temp == null) Cpu.Temp = p.Cpu;
            if (utile) essaisPrecis = ESSAIS;
            else if (--essaisPrecis == 0) p.Fermer(); // pilote ou droits absents
        }
        catch (Exception ex) // bibliothèque externe facultative : le widget doit continuer sans elle
        {
            Console.WriteLine("Capteur précis : " + ex.Message);
            essaisPrecis = 0;
        }
    }

    IntPtr pdh, compteur;
    bool pdhAbsent, zoneVivante;
    double? zone0;

    double? TempWindows()
    {
        if (pdhAbsent) return null;
        if (pdh == IntPtr.Zero
            && (PdhOpenQuery(null, IntPtr.Zero, out pdh) != 0
                || PdhAddEnglishCounter(pdh, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out compteur) != 0))
        {
            pdhAbsent = true;
            return null;
        }
        if (PdhCollectQueryData(pdh) != 0) return null;
        const int DOUBLE = 0x200;
        int taille = 0, nombre;
        PdhGetFormattedCounterArray(compteur, DOUBLE, ref taille, out nombre, IntPtr.Zero);
        if (taille == 0) return null;
        IntPtr tampon = Marshal.AllocHGlobal(taille);
        try
        {
            if (PdhGetFormattedCounterArray(compteur, DOUBLE, ref taille, out nombre, tampon) != 0) return null;
            double max = 0;
            for (int i = 0; i < nombre; i++)
            {
                IntPtr e = IntPtr.Add(tampon, i * 24); // nom, état, valeur (x64)
                if (Marshal.ReadInt32(e, 8) <= 1) max = Math.Max(max, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(e, 16)));
            }
            double t = max / 10 - 273.15;
            if (t < 5 || t > 125) return null;
            // Beaucoup de cartes mères renvoient une valeur fixe : rien n'est affiché tant qu'elle n'a pas bougé.
            if (zone0 == null) zone0 = t;
            zoneVivante |= Math.Abs(t - zone0.Value) >= 1;
            return zoneVivante ? t : (double?)null;
        }
        finally { Marshal.FreeHGlobal(tampon); }
    }

    public void LireAmd()
    {
        Cpu.Temp = GpuIntegre.Charge = GpuIntegre.Temp = null;
        if (adlAbsent) return;
        try
        {
            if (adl == IntPtr.Zero && ADL2_Main_Control_Create(allouer, 1, out adl) != 0)
            {
                adl = IntPtr.Zero;
                return;
            }
            int[] d = new int[1024]; // taille, puis 256 paires (présent, valeur)
            if (ADL2_New_QueryPMLogData_Get(adl, 0, d) != 0)
            {
                ADL2_Main_Control_Destroy(adl); // pilote redémarré : nouvel essai au prochain cycle
                adl = IntPtr.Zero;
                return;
            }
            Cpu.Temp = Valeur(d, 32);
            if (Cpu.Temp == null) return; // sans capteur CPU, c'est une carte AMD dédiée
            GpuIntegre.Temp = Valeur(d, 28);
            GpuIntegre.Charge = Valeur(d, 19);
            integreVu |= GpuIntegre.Temp != null;
        }
        catch (DllNotFoundException) { adlAbsent = true; }
        catch (EntryPointNotFoundException) { adlAbsent = true; }
    }

    // Capteur absent, ou température nulle : mesure indisponible.
    static double? Valeur(int[] d, int capteur)
    {
        int v = d[2 + 2 * capteur];
        return d[1 + 2 * capteur] != 0 && (v > 0 || capteur == 19) ? v : (double?)null;
    }

    void LireGpu()
    {
        Gpu.Charge = Gpu.Temp = null;
        Gpu.Texte = null;
        if (nvAbsent) return;
        try
        {
            if (nvGpu == IntPtr.Zero)
            {
                if (nvmlInit_v2() != 0) return;
                if (nvmlDeviceGetHandleByIndex_v2(0, out nvGpu) != 0)
                {
                    nvGpu = IntPtr.Zero;
                    nvmlShutdown();
                    return;
                }
            }
            uint t;
            if (nvmlDeviceGetTemperature(nvGpu, 0, out t) != 0)
            {
                nvGpu = IntPtr.Zero;
                nvmlShutdown();
                return;
            }
            // Une puce endormie répond 0 °C ; ne rien demander d'autre évite de la réveiller.
            if (t == 0) { Gpu.Texte = "veille"; return; }
            Gpu.Temp = t;
            Utilisation u;
            if (nvmlDeviceGetUtilizationRates(nvGpu, out u) == 0) Gpu.Charge = u.Gpu;
        }
        catch (DllNotFoundException) { nvAbsent = true; }
        catch (EntryPointNotFoundException) { nvAbsent = true; }
    }

    void LireRam()
    {
        Memoire m = new Memoire();
        m.Taille = (uint)Marshal.SizeOf(typeof(Memoire));
        Ram.Temp = tempRam;
        Ram.Charge = null;
        Ram.Texte = null;
        if (!GlobalMemoryStatusEx(ref m)) return;
        Ram.Charge = 100.0 * (m.Total - m.Libre) / m.Total;
        Ram.Texte = ((m.Total - m.Libre) / 1073741824.0).ToString("0.0") + " Go";
    }

    void LireSsd()
    {
        Ssd.Charge = Ssd.Temp = null;
        if (disque.IsInvalid) return;
        int n;
        byte[] o = new byte[512];
        if (DeviceIoControl(disque, 0x70020 /* IOCTL_DISK_PERFORMANCE */, null, 0, o, o.Length, out n, IntPtr.Zero))
        {
            long repos = BitConverter.ToInt64(o, 32), temps = BitConverter.ToInt64(o, 56);
            Ssd.Charge = Pourcent(repos - dIdle0, temps - dTemps0);
            dIdle0 = repos;
            dTemps0 = temps;
        }
        byte[] q = new byte[12];
        q[0] = 52; // StorageDeviceTemperatureProperty
        if (DeviceIoControl(disque, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, q, q.Length, o, o.Length, out n, IntPtr.Zero)
            && n >= 28 && BitConverter.ToUInt16(o, 12) > 0)
        {
            short t = BitConverter.ToInt16(o, 26);
            if (t > 0) Ssd.Temp = t;
        }
    }

    // Part occupée d'un intervalle, à partir du temps inactif et du temps total.
    public static double? Pourcent(long inactif, long total)
    {
        if (total <= 0) return null;
        return Math.Max(0, Math.Min(100, 100.0 * (total - inactif) / total));
    }

    delegate IntPtr Allouer(int taille);
    static readonly Allouer allouer = Marshal.AllocCoTaskMem;

    [StructLayout(LayoutKind.Sequential)]
    struct Utilisation { public uint Gpu, Memoire; }

    [StructLayout(LayoutKind.Sequential)]
    struct Memoire
    {
        public uint Taille, Charge;
        public ulong Total, Libre, TotalPage, LibrePage, TotalVirtuel, LibreVirtuel, LibreEtendu;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out long idle, out long noyau, out long user);
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref Memoire m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string nom, uint acces, uint partage, IntPtr secu, uint creation, uint attributs, IntPtr modele);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] e, int te, byte[] s, int ts, out int n, IntPtr ov);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
    static extern int PdhOpenQuery(string source, IntPtr donnee, out IntPtr requete);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    static extern int PdhAddEnglishCounter(IntPtr requete, string chemin, IntPtr donnee, out IntPtr compteur);
    [DllImport("pdh.dll")]
    static extern int PdhCollectQueryData(IntPtr requete);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    static extern int PdhGetFormattedCounterArray(IntPtr compteur, int format, ref int taille, out int nombre, IntPtr tampon);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Create(Allouer a, int connectes, out IntPtr ctx);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_New_QueryPMLogData_Get(IntPtr ctx, int adaptateur, [In, Out] int[] donnees);
    [DllImport("nvml.dll")]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll")]
    static extern int nvmlShutdown();
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr gpu);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetTemperature(IntPtr gpu, int capteur, out uint t);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetUtilizationRates(IntPtr gpu, out Utilisation u);
}

class Widget : Form
{
    public const string CleReglages = @"Software\MoniteurPC";
    const string CleDemarrage = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string NomDemarrage = "MoniteurPC";

    static readonly Color Fond = Color.FromArgb(0x13, 0x1C, 0x2D);
    static readonly Color Rail = Color.FromArgb(0x2B, 0x38, 0x50);
    static readonly Color Jaune = Color.FromArgb(0xE1, 0xBB, 0x62);
    static readonly Color Clair = Color.FromArgb(0xF2, 0xF4, 0xF8);
    static readonly Color Gris = Color.FromArgb(0xA3, 0xAF, 0xC2);
    static readonly Color Orange = Color.FromArgb(0xFF, 0x9F, 0x43);
    static readonly Color Rouge = Color.FromArgb(0xFF, 0x6B, 0x6B);

    readonly Capteurs capteurs = new Capteurs();
    Mesure[] affichees;
    readonly Font gras = new Font("Segoe UI Semibold", 10f);
    readonly Font normal = new Font("Segoe UI", 10f);
    readonly float k;

    Widget()
    {
        using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
        Text = "Moniteur PC";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Fond;
        capteurs.LireAmd(); // la hauteur dépend de la présence d'un GPU intégré
        Afficher(capteurs.Toutes);

        StartPosition = FormStartPosition.Manual;
        Rectangle ecran = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(ecran.Right - Width - P(16), ecran.Top + P(16));
        using (RegistryKey r = Registry.CurrentUser.OpenSubKey(CleReglages))
        {
            TopMost = r == null || !0.Equals(r.GetValue("PremierPlan"));
            if (r != null && r.GetValue("X") is int && r.GetValue("Y") is int)
            {
                Point p = new Point((int)r.GetValue("X"), (int)r.GetValue("Y"));
                // Ignore une position sur un écran débranché depuis.
                foreach (Screen s in Screen.AllScreens)
                    if (s.WorkingArea.Contains(p.X + Width / 2, p.Y + Height / 2))
                        Location = new Point(
                            Math.Max(s.WorkingArea.Left, Math.Min(p.X, s.WorkingArea.Right - Width)),
                            Math.Max(s.WorkingArea.Top, Math.Min(p.Y, s.WorkingArea.Bottom - Height)));
            }
        }

        CreerMenu();
    }

    void Afficher(Mesure[] lues)
    {
        if (affichees == null || affichees.Length != lues.Length)
        {
            ClientSize = new Size(P(322), P(20 + 26 * lues.Length));
            using (GraphicsPath p = Arrondi(new RectangleF(0, 0, Width, Height), P(10))) Region = new Region(p);
        }
        affichees = lues;
        Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Hors du fil d'affichage : le réveil de la carte NVIDIA peut bloquer une lecture.
        new Thread(Surveiller) { IsBackground = true }.Start();
    }

    void Surveiller()
    {
        capteurs.Lire(); // point de départ : la charge se calcule entre deux lectures
        while (true)
        {
            Thread.Sleep(1000);
            capteurs.Lire();
            Mesure[] lues = capteurs.Toutes;
            try { BeginInvoke((MethodInvoker)delegate { Afficher(lues); }); }
            catch (InvalidOperationException) { return; } // fenêtre fermée
        }
    }

    void CreerMenu()
    {
        ToolStripMenuItem plan = new ToolStripMenuItem("Toujours au premier plan") { Checked = TopMost, CheckOnClick = true };
        plan.CheckedChanged += delegate { TopMost = plan.Checked; Enregistrer(); };

        ToolStripMenuItem auto = new ToolStripMenuItem("Lancer au démarrage de Windows") { CheckOnClick = true };
        auto.Checked = AuDemarrage();
        if (auto.Checked && !Admin) ReglerDemarrage(true, Application.ExecutablePath); // suit le fichier si l'utilisateur l'a déplacé
        auto.CheckedChanged += delegate { ReglerDemarrage(auto.Checked, Application.ExecutablePath); };

        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.Add(plan);
        ContextMenuStrip.Items.Add(auto);
        if (Installation.EstInstalle)
            ContextMenuStrip.Items.Add("Désinstaller…", null, delegate { Installation.Relancer("--desinstaller"); });
        else
            ContextMenuStrip.Items.Add("Installer…", null, delegate { Installation.Relancer("--installer"); });
        ContextMenuStrip.Items.Add(new ToolStripSeparator());
        ContextMenuStrip.Items.Add("Quitter", null, delegate { Close(); });
    }

    public static readonly bool Admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    static bool TacheExiste { get { return File.Exists(Path.Combine(Environment.SystemDirectory, @"Tasks\" + NomDemarrage)); } }

    static bool AuDemarrage()
    {
        if (Admin && TacheExiste) return true;
        using (RegistryKey r = Registry.CurrentUser.OpenSubKey(CleDemarrage)) return r != null && r.GetValue(NomDemarrage) != null;
    }

    // Windows ignore la clé Run pour un programme admin : dans ce cas, une tâche planifiée la remplace.
    public static void ReglerDemarrage(bool actif, string exe)
    {
        using (RegistryKey r = Registry.CurrentUser.CreateSubKey(CleDemarrage))
        {
            if (actif && !Admin) r.SetValue(NomDemarrage, "\"" + exe + "\"");
            else r.DeleteValue(NomDemarrage, false);
        }
        if (!Admin) return;
        if (!actif)
        {
            if (TacheExiste) Schtasks("/delete /f /tn " + NomDemarrage);
            return;
        }
        string f = Path.GetTempFileName();
        File.WriteAllText(f, TacheXml(exe, WindowsIdentity.GetCurrent().Name), System.Text.Encoding.Unicode);
        Schtasks("/create /f /tn " + NomDemarrage + " /xml \"" + f + "\"");
        File.Delete(f);
    }

    static void Schtasks(string arguments)
    {
        ProcessStartInfo i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
        i.UseShellExecute = false;
        i.CreateNoWindow = true;
        using (Process p = Process.Start(i))
        {
            p.WaitForExit();
            if (p.ExitCode != 0) MessageBox.Show("Le démarrage automatique n'a pas pu être réglé.", "Moniteur PC");
        }
    }

    static string TacheXml(string exe, string utilisateur)
    {
        exe = System.Security.SecurityElement.Escape(exe);
        utilisateur = System.Security.SecurityElement.Escape(utilisateur);
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
            + "<Triggers><LogonTrigger><UserId>" + utilisateur + "</UserId></LogonTrigger></Triggers>"
            + "<Principals><Principal id=\"A\"><UserId>" + utilisateur + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
            + "<Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>"
            + "<Actions Context=\"A\"><Exec><Command>" + exe + "</Command></Exec></Actions></Task>";
    }

    void Enregistrer()
    {
        using (RegistryKey r = Registry.CurrentUser.CreateSubKey(CleReglages))
        {
            r.SetValue("X", Left);
            r.SetValue("Y", Top);
            r.SetValue("PremierPlan", TopMost ? 1 : 0);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams c = base.CreateParams;
            c.ExStyle |= 0x80; // WS_EX_TOOLWINDOW : absent d'Alt+Tab
            return c;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
        Enregistrer();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = P(10);
        foreach (Mesure m in affichees)
        {
            Ecrire(g, m.Nom, gras, Clair, P(12), y, P(90), TextFormatFlags.Left);

            Color c = m.Temp == null || m.Temp < m.Chaud ? Jaune : m.Temp < m.Critique ? Orange : Rouge;
            RectangleF rail = new RectangleF(P(108), y + P(10), P(88), P(6));
            Barre(g, rail, Rail);
            if (m.Charge > 0)
            {
                rail.Width = Math.Max(rail.Height, (float)(rail.Width * m.Charge.Value / 100));
                Barre(g, rail, c);
            }

            // RAM avec température : les Go prennent la place du pourcentage, déjà visible sur la barre.
            string milieu = m.Temp != null && m.Texte != null ? m.Texte : m.Charge == null ? "—" : m.Charge.Value.ToString("0") + " %";
            Ecrire(g, milieu, normal, Clair, P(200), y, P(50), TextFormatFlags.Right);
            string droite = m.Temp != null ? (m.Approx ? "~" : "") + m.Temp.Value.ToString("0") + " °C" : m.Texte ?? "—";
            Ecrire(g, droite, m.Temp != null ? gras : normal, m.Temp == null ? Gris : c == Jaune ? Clair : c, P(250), y, P(62), TextFormatFlags.Right);
            y += P(26);
        }
    }

    static void Ecrire(Graphics g, string s, Font f, Color c, int x, int y, int l, TextFormatFlags alignement)
    {
        TextRenderer.DrawText(g, s, f, new Rectangle(x, y, l, (int)(26 * g.DpiX / 96)), c,
            alignement | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    static void Barre(Graphics g, RectangleF r, Color c)
    {
        using (GraphicsPath p = Arrondi(r, r.Height / 2))
        using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
    }

    static GraphicsPath Arrondi(RectangleF r, float rayon)
    {
        float d = rayon * 2;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    int P(int v) { return (int)Math.Round(v * k); }

    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    // Autocontrôle : Moniteur.exe --test | more
    static int Tester()
    {
        bool ok = Capteurs.Pourcent(25, 100) == 75 && Capteurs.Pourcent(0, 0) == null
               && Capteurs.Pourcent(120, 100) == 0 && Capteurs.Pourcent(-5, 100) == 100;
        Capteurs c = new Capteurs();
        c.Lire();
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(1000);
            Stopwatch t = Stopwatch.StartNew();
            c.Lire();
            Console.WriteLine("Lecture en " + t.ElapsedMilliseconds + " ms");
            foreach (Mesure m in c.Toutes)
            {
                Console.WriteLine("  {0} charge={1:0.0} temp={2} {3}{4}", m.Nom, m.Charge, m.Temp, m.Texte, m.Approx ? "(capteur Windows)" : "");
                ok &= !(m.Charge < 0 || m.Charge > 100 || m.Temp <= 0 || m.Temp > 125);
            }
            ok &= c.Cpu.Charge != null && c.Ram.Charge > 0;
        }
        Console.WriteLine(ok ? "OK" : "ECHEC");
        return ok ? 0 : 1;
    }

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += CapteurPrecis.Resoudre;
        if (args.Length == 1 && args[0] == "--test") return Tester();
        if (args.Length == 1 && args[0] == "--installer") return Installation.Installer();
        if (args.Length == 1 && args[0] == "--desinstaller") return Installation.Desinstaller();
        Application.EnableVisualStyles();
        if (Installation.EstInstalle ? !Admin && Installation.Relancer("") : Installation.Proposer()) return 0;
        try
        {
            using (Mutex unique = new Mutex(false, @"Local\MoniteurPC"))
            {
                // Attend un peu : lors d'un passage en administrateur, l'ancienne fenêtre se ferme.
                try { if (!unique.WaitOne(3000)) return 0; }
                catch (AbandonedMutexException) { }
                Application.Run(new Widget());
            }
        }
        catch (UnauthorizedAccessException) { } // déjà ouvert en administrateur
        return 0;
    }
}

static class Installation
{
    static readonly string Dossier = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Moniteur PC");
    static readonly string Exe = Path.Combine(Dossier, "Moniteur.exe");
    static readonly string Raccourci = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Moniteur PC.lnk");
    const string CleProgramme = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MoniteurPC";
    const string ClePilote = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
    const string UrlPilote = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    const string Sha256Pilote = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    public static bool EstInstalle { get { return string.Equals(Application.ExecutablePath, Exe, StringComparison.OrdinalIgnoreCase); } }

    // Vrai si l'installation prend le relais.
    public static bool Proposer()
    {
        using (RegistryKey r = Registry.CurrentUser.CreateSubKey(Widget.CleReglages))
        {
            if (r.GetValue("SansInstallation") != null) return false;
            DialogResult choix = MessageBox.Show(
                "Installer Moniteur PC sur cet ordinateur ?\n\n"
                + "Oui : copie le programme dans Program Files, installe le pilote PawnIO pour lire les températures précises, "
                + "et lance le widget à chaque démarrage de Windows.\n"
                + "PawnIO accède directement au matériel : certains antivirus ou anti-triches de jeux peuvent le refuser.\n\n"
                + "Non : lance seulement le widget, sans rien installer.",
                "Moniteur PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (choix == DialogResult.Yes) return Relancer("--installer");
            r.SetValue("SansInstallation", 1);
            return false;
        }
    }

    public static bool Relancer(string argument)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath, argument) { Verb = "runas", UseShellExecute = true });
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // demande de droits refusée
    }

    // shortcut: le démarrage automatique vise le compte qui donne les droits admin, à revoir pour un compte Windows standard
    public static int Installer()
    {
        try
        {
            FermerAutres();
            bool premiere = !File.Exists(Exe);
            Directory.CreateDirectory(Dossier);
            if (!EstInstalle) File.Copy(Application.ExecutablePath, Exe, true);
            DeleteFile(Exe + ":Zone.Identifier"); // évite l'avertissement « fichier venant d'Internet » à chaque lancement
            string probleme = InstallerPilote();
            if (premiere) Widget.ReglerDemarrage(true, Exe);
            CreerRaccourci();
            using (RegistryKey r = Registry.LocalMachine.CreateSubKey(CleProgramme))
            {
                r.SetValue("DisplayName", "Moniteur PC");
                r.SetValue("DisplayIcon", Exe);
                r.SetValue("DisplayVersion", Application.ProductVersion);
                r.SetValue("UninstallString", "\"" + Exe + "\" --desinstaller");
                r.SetValue("NoModify", 1);
                r.SetValue("NoRepair", 1);
            }
            if (probleme != null) MessageBox.Show(probleme, "Moniteur PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false });
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show("L'installation a échoué : " + e.Message, "Moniteur PC", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // Renvoie null si tout va bien, sinon le message à afficher : le widget reste utilisable sans le pilote.
    static string InstallerPilote()
    {
        using (RegistryKey r = Registry.LocalMachine.OpenSubKey(ClePilote)) if (r != null) return null;
        string f = Path.Combine(Dossier, "PawnIO_setup.exe"); // dossier protégé : personne ne peut changer le fichier entre contrôle et lancement
        try
        {
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            using (System.Net.WebClient w = new System.Net.WebClient()) w.DownloadFile(UrlPilote, f);
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(f))).Replace("-", "") != Sha256Pilote)
                    return "Le pilote PawnIO téléchargé n'est pas celui attendu : il n'a pas été installé.";
            using (Process p = Process.Start(new ProcessStartInfo(f, "-install -silent") { UseShellExecute = false }))
            {
                p.WaitForExit();
                if (p.ExitCode == 3010) return "Redémarre le PC pour finir l'installation du pilote PawnIO.";
                return p.ExitCode == 0 ? null : "Le pilote PawnIO n'a pas pu être installé (code " + p.ExitCode + ").";
            }
        }
        catch (Exception e) { return "Le pilote PawnIO n'a pas pu être installé : " + e.Message; }
        finally { File.Delete(f); }
    }

    static void CreerRaccourci()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic l = shell.CreateShortcut(Raccourci);
        l.TargetPath = Exe;
        l.Save();
    }

    public static int Desinstaller()
    {
        if (!Widget.Admin) return Relancer("--desinstaller") ? 0 : 1;
        if (MessageBox.Show("Désinstaller Moniteur PC ?\n\nLe pilote PawnIO reste en place, car d'autres programmes peuvent s'en servir. "
            + "Tu peux le retirer dans Paramètres, Applications.", "Moniteur PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
        FermerAutres();
        Widget.ReglerDemarrage(false, Exe);
        File.Delete(Raccourci);
        Registry.LocalMachine.DeleteSubKeyTree(CleProgramme, false);
        Registry.CurrentUser.DeleteSubKeyTree(Widget.CleReglages, false);
        // Un programme ne peut pas supprimer son propre fichier : cmd s'en charge une fois celui-ci fermé.
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/c ping -n 4 127.0.0.1 >nul & rd /s /q \"" + Dossier + "\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
        return 0;
    }

    static void FermerAutres()
    {
        int moi = Process.GetCurrentProcess().Id;
        List<int> pids = new List<int>();
        for (IntPtr h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, null, "Moniteur PC")) != IntPtr.Zero; )
        {
            int pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == moi || pids.Contains(pid)) continue;
            pids.Add(pid);
            PostMessage(h, 0x10 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        }
        foreach (int pid in pids)
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    if (p.ProcessName.StartsWith("Moniteur", StringComparison.OrdinalIgnoreCase) && !p.WaitForExit(5000)) p.Kill();
            }
            catch (ArgumentException) { } // déjà fermé
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool DeleteFile(string nom);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr apres, string classe, string titre);
    [DllImport("user32.dll")]
    static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
}
