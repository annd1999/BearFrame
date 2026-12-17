using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

public sealed class MainForm : Form
{
    // Compose child controls before Windows presents the first frame.
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return parameters;
        }
    }

    static readonly Color bg = Color.FromArgb(247,248,250), paper = Color.White;
    static readonly Color ink = Color.FromArgb(24,30,42), muted = Color.FromArgb(102,113,132);
    static readonly Color accent = Color.FromArgb(255,105,18), line = Color.FromArgb(225,229,235);
    static readonly Font title = new Font("Noto Serif SC",34,FontStyle.Bold,GraphicsUnit.Pixel);
    static readonly Font section = new Font("Noto Serif SC",26,FontStyle.Bold,GraphicsUnit.Pixel);
    static readonly Font body = new Font("Noto Sans SC",18,FontStyle.Regular,GraphicsUnit.Pixel);
    static readonly Font small = new Font("Noto Sans SC",16,FontStyle.Regular,GraphicsUnit.Pixel);
    static readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"OSPTEKFrameManager","frame-ip.txt");
    static readonly string planNamesFile = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData),"OSPTEKFrameManager","plan-names.txt");
    static readonly string planPathsFile = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData),"OSPTEKFrameManager","plan-paths.txt");
    static readonly string planOptionsFile = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData),"OSPTEKFrameManager","plan-options.txt");
    static readonly string greetingFile = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData),"OSPTEKFrameManager","gallery-greetings.txt");
    static readonly string[] greetings = {
        "🐻小熊正在挑选今天要看的画。", "🎨今天想看点什么？",
        "☁️今日宜：安静欣赏，不必匆忙。", "☀️你今天真好看！"
    };
    readonly Random greetingRandom = new Random();
    readonly bool[] greetingEnabled = { true,true,true,true };
    readonly GalleryStore store = new GalleryStore();
    enum PageMode { Overview, Album, Pomodoro, Music, Device, Other }
    PageMode pageMode = PageMode.Overview;
    readonly Panel gallery = new Panel(), device = new Panel(), pomodoro = new Panel(),
        music = new Panel(), other = new Panel();
    TableLayoutPanel albumColumns;
    Panel topHeader, mainContent;
    Bitmap masterBackground;
    readonly Dictionary<string,Bitmap> thumbnailCache=new Dictionary<string,Bitmap>();
    Label sidebarToolsLabel, sidebarSettingsLabel;
    Func<Task> refreshMusic;
    readonly Panel overview = new Panel();
    CardPanel masterCard;
    Label updateStatus;
    SoftButton updateButton;
    Panel masterOptions;
    SoftButton masterEntry;
    PictureBox sidebarLogo;
    PictureBox currentFrameImage;
    Label currentFrameHint;
    SoftButton homeNext, homePause, homeClear;
    Bitmap monochromeLogo, colorfulLogo, catMasterImage;
    Icon monochromeIcon, colorfulIcon;
    SoftButton overviewPlan, albumRename;
    readonly FlowLayoutPanel albums = new FlowLayoutPanel(), photos = new FlowLayoutPanel(),
        overviewList = new FlowLayoutPanel();
    Label count, caption, status, connection, deviceStatus, deviceDetails, networkStatus,
        storageDetails, pageHeading, pageSummary, masterHint, masterPrompt;
    CheckBox[] greetingChecks;
    PictureBox preview;
    TextBox ip, password;
    ComboBox network, colorMode;
    SoftButton send, import, connect, configure, scan, galleryNav, deviceNav,
        otherNav, pomodoroNav, musicNav, manageButton;
    SoftButton editButton, deleteOne;
    NumericUpDown pomoFocus, pomoRest, pomoCycles, pomoVolume;
    Label pomoClock, pomoStage, pomoProgress, pomoHint;
    SoftButton pomoPause;
    bool pomoLoaded, pomoRunning, pomoPaused;
    int pomoRemaining;
    FrameData frame;
    FrameStatus latestFrameStatus;
    string currentAlbum, currentPhoto;
    string[] planNames = new string[0];
    string[] planPaths = new string[0];
    int planInterval=300, planStart, planEnd;
    bool planShuffle;
    string currentFramePath;
    int manualBaseSlot=-2;
    Point dragStart;
    bool connected, busy, connecting;
    bool masterUnlocked;
    bool masterActive;
    bool syncingColorMode;
    string framePort;
    bool polling;
    int displayedFrameRevision;
    int requestedFrameRevision;
    bool fetchingFrame;
    readonly Timer statusTimer = new Timer { Interval=5000 };
    readonly Timer clockTimer = new Timer { Interval=1000 };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute,
        ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    public MainForm()
    {
        Text = "小熊画集";
        currentAlbum=store.DefaultAlbumName;
        LoadGreetings();
        LoadBranding();
        Icon = monochromeIcon;
        ClientSize = new Size(1320,820);
        MinimumSize = new Size(1120,690);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = bg; Font = body; AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        var header = new Panel { Dock=DockStyle.Top, Height=104, BackColor=bg };
        topHeader=header;
        Controls.Add(header);
        pageHeading=L(header,"照片画廊",title,ink,34,17,400,46);
        pageSummary=L(header,"管理画集并预览六色画面",small,muted,37,67,440,25);
        albumRename=B(header,"✎",false,240,23,42,38);
        albumRename.Click += (s,e) => RenameAlbum(currentAlbum);
        connection = L(header,"○  相框未连接",small,muted,0,38,300,30);
        header.Resize += (s,e) => connection.Left=header.Width-335;
        var footer = new Panel { Dock=DockStyle.Bottom, Height=36, BackColor=paper };
        Controls.Add(footer);
        status = L(footer,"就绪",small,muted,25,5,900,25);
        var sidebar = new Panel { Dock=DockStyle.Left, Width=224, BackColor=paper,
            AutoScroll=true };
        Controls.Add(sidebar);
        sidebar.Paint += (s,e) => e.Graphics.DrawLine(new Pen(line),223,0,223,sidebar.Height);
        sidebarLogo = new PictureBox { Left=18,Top=21,Width=58,Height=58,
            SizeMode=PictureBoxSizeMode.Zoom,Image=monochromeLogo };
        sidebar.Controls.Add(sidebarLogo);
        L(sidebar,"小熊画集",new Font("Noto Serif SC",20,FontStyle.Bold,GraphicsUnit.Pixel),
            ink,80,31,130,39);
        sidebar.Paint += (s,e) => e.Graphics.DrawLine(new Pen(line),16,107,207,107);
        galleryNav=B(sidebar,"▣   照片画廊",false,17,132,190,46);
        galleryNav.TextAlign=ContentAlignment.MiddleLeft;
        galleryNav.Click += (s,e) => Page(PageMode.Overview);
        L(sidebar,"画集",new Font("Noto Serif SC",20,FontStyle.Bold,GraphicsUnit.Pixel),ink,25,192,120,30);
        B(sidebar,"＋",false,170,193,36,30).Click += (s,e) => NewAlbum();
        albums.SetBounds(17,232,190,112); albums.FlowDirection=FlowDirection.TopDown;
        albums.WrapContents=false; albums.AutoScroll=false; albums.BackColor=paper;
        sidebar.Controls.Add(albums);
        sidebarToolsLabel=L(sidebar,"工具",new Font("Noto Serif SC",20,FontStyle.Bold,GraphicsUnit.Pixel),ink,25,365,120,30);
        pomodoroNav=B(sidebar,"🍅  番茄钟",false,17,400,190,43);
        pomodoroNav.TextAlign=ContentAlignment.MiddleLeft;
        pomodoroNav.Click += (s,e) => Page(PageMode.Pomodoro);
        musicNav=B(sidebar,"🎵  播放音乐",false,17,450,190,43);
        musicNav.TextAlign=ContentAlignment.MiddleLeft;
        musicNav.Click += (s,e) => Page(PageMode.Music);
        sidebarSettingsLabel=L(sidebar,"设置",new Font("Noto Serif SC",20,FontStyle.Bold,GraphicsUnit.Pixel),ink,25,515,155,30);
        deviceNav=B(sidebar,"⚙️  连接",false,17,550,190,43);
        deviceNav.TextAlign=ContentAlignment.MiddleLeft;
        deviceNav.Click += (s,e) => Page(PageMode.Device);
        otherNav=B(sidebar,"🐈  其他",false,17,600,190,43);
        otherNav.TextAlign=ContentAlignment.MiddleLeft;
        otherNav.Click += (s,e) => Page(PageMode.Other);
        var content = new Panel { Dock=DockStyle.Fill, BackColor=bg };
        mainContent=content;
        Controls.Add(content); content.BringToFront();
        gallery.Dock=DockStyle.Fill; gallery.BackColor=bg;
        device.Dock=DockStyle.Fill; device.BackColor=bg; device.AutoScroll=true;
        content.Controls.Add(gallery); content.Controls.Add(device);
        content.Controls.Add(pomodoro); content.Controls.Add(music);
        content.Controls.Add(other);
        BuildGallery(); BuildDevice(); BuildPomodoro(); BuildMusic(); BuildMaster();
        ip.Text=LoadIp();
        try { if(File.Exists(planNamesFile)) planNames=File.ReadAllLines(planNamesFile); }
        catch(IOException) { }
        try { if(File.Exists(planPathsFile)) planPaths=File.ReadAllLines(planPathsFile);
            if(File.Exists(planOptionsFile)) { string[] parts=File.ReadAllLines(planOptionsFile);
                if(parts.Length==4) { planInterval=Int32.Parse(parts[0]);
                    planShuffle=Boolean.Parse(parts[1]); planStart=Int32.Parse(parts[2]);
                    planEnd=Int32.Parse(parts[3]); } } }
        catch(Exception) { planPaths=new string[0]; }
        RefreshAlbums();
        Page(PageMode.Overview);
        UpdateButtons();
        statusTimer.Tick += async (s,e) => await PollStatus();
        clockTimer.Tick += (s,e) => {
            if(pomoRunning && !pomoPaused && pomoRemaining>0) {
                pomoRemaining--; RenderPomodoroClock();
            }
        };
        clockTimer.Start();
        Shown += async (s,e) => await Connect(false);
        FormClosed += (s,e) => { statusTimer.Stop(); statusTimer.Dispose();
            clockTimer.Stop(); clockTimer.Dispose();
            if(frame!=null) frame.Dispose(); ClearCards();
            if(currentFrameImage.Image!=null) currentFrameImage.Image.Dispose();
            monochromeLogo.Dispose(); colorfulLogo.Dispose(); catMasterImage.Dispose();
            if(masterBackground!=null) masterBackground.Dispose();
            foreach(Bitmap thumb in thumbnailCache.Values) thumb.Dispose();
            monochromeIcon.Dispose(); colorfulIcon.Dispose(); };
    }

    void LoadBranding()
    {
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("bear_bw.png"))
        using(var image=Image.FromStream(source)) monochromeLogo=new Bitmap(image);
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("bear_color.png"))
        using(var image=Image.FromStream(source)) colorfulLogo=new Bitmap(image);
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("cat_master.png"))
        using(var image=Image.FromStream(source)) catMasterImage=new Bitmap(image);
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("master_background.png"))
        using(var image=Image.FromStream(source)) masterBackground=new Bitmap(image);
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("bear_bw.ico"))
            monochromeIcon=new Icon(source);
        using(var source=typeof(MainForm).Assembly.GetManifestResourceStream("bear_color.ico"))
            colorfulIcon=new Icon(source);
    }

    void RefreshBranding()
    {
        sidebarLogo.Image=masterActive?colorfulLogo:monochromeLogo;
        Icon=masterActive?colorfulIcon:monochromeIcon;
        if(masterActive) {
            topHeader.BackgroundImage=masterBackground;
            topHeader.BackgroundImageLayout=ImageLayout.Stretch;
            mainContent.BackgroundImage=masterBackground;
            mainContent.BackgroundImageLayout=ImageLayout.Stretch;
            MakeBackgroundTransparent(topHeader);
            MakeBackgroundTransparent(mainContent);
        } else {
            topHeader.BackgroundImage=null;
            mainContent.BackgroundImage=null;
            MakeBackgroundOpaque(topHeader);
            MakeBackgroundOpaque(mainContent);
        }
    }

    void MakeBackgroundTransparent(Control parent)
    {
        foreach(Control child in parent.Controls) {
            if(child.BackColor==bg) child.BackColor=Color.Transparent;
            MakeBackgroundTransparent(child);
        }
    }
    void MakeBackgroundOpaque(Control parent)
    {
        foreach(Control child in parent.Controls) {
            if(child.BackColor==Color.Transparent) child.BackColor=bg;
            MakeBackgroundOpaque(child);
        }
    }

    static Label L(Control parent,string text,Font font,Color color,int x,int y,int w,int h)
    {
        var c=new Label { Text=text,Font=font,ForeColor=color,BackColor=parent.BackColor,
            Left=x,Top=y,Width=w,Height=h,TextAlign=ContentAlignment.MiddleLeft };
        parent.Controls.Add(c); return c;
    }
    static SoftButton B(Control parent,string text,bool primary,int x,int y,int w,int h)
    {
        var c=new SoftButton { Text=text,Left=x,Top=y,Width=w,Height=h,Font=body,
            Primary=primary,Cursor=Cursors.Hand };
        parent.Controls.Add(c); return c;
    }
    void BuildGallery()
    {
        gallery.Padding=new Padding(20,4,20,18);
        var right=new CardPanel { Dock=DockStyle.Fill,BackColor=paper,Margin=Padding.Empty };
        L(right,"相框预览",section,ink,24,20,285,42);
        L(right,"六色量化与抖动算法预览",small,muted,26,62,280,25);
        colorMode=new ComboBox { Left=24,Top=88,Width=292,Height=30,
            DropDownStyle=ComboBoxStyle.DropDownList,Font=small };
        colorMode.Items.AddRange(new object[] { "Floyd–Steinberg（原版）", "Atkinson 六色" });
        colorMode.SelectedIndex=0;
        colorMode.SelectedIndexChanged += async (s,e) => {
            if(syncingColorMode) return;
            if(currentPhoto!=null) await Select(currentPhoto);
            if(connected) try {
                FrameEncoder.ColorMode mode=colorMode.SelectedIndex==1 ?
                    FrameEncoder.ColorMode.Atkinson : FrameEncoder.ColorMode.FloydSteinberg;
                await Task.Run(() => FrameClient.SetColorMode(ip.Text.Trim(),mode));
            } catch(Exception ex) { Notice("设备抖动模式未保存："+ex.Message,true); }
        };
        right.Controls.Add(colorMode);
        var mat=new Panel { Left=24,Top=128,Width=292,Height=346,BackColor=Color.FromArgb(240,242,245) };
        right.Controls.Add(mat);
        preview=new PictureBox { Left=16,Top=15,Width=260,Height=340,
            BackColor=Color.White,SizeMode=PictureBoxSizeMode.Zoom };
        mat.Controls.Add(preview);
        caption=L(right,"选择照片后生成六色预览",small,muted,24,491,292,40);
        caption.TextAlign=ContentAlignment.TopCenter;
        send=B(right,"立即显示在相框",true,24,549,292,44);
        send.Click += async (s,e) => await Send();
        var refreshHint=L(right,"约 30 秒 · 不保存到相框",small,muted,26,603,280,26);
        right.Resize += (s,e) => {
            mat.Height=Math.Max(200,Math.Min(346,right.ClientSize.Height-284));
            preview.Height=mat.Height-30;
            caption.Top=mat.Bottom+16;
            send.Top=caption.Bottom+15;
            refreshHint.Top=send.Bottom+9;
        };
        var center=new CardPanel { Dock=DockStyle.Fill,BackColor=paper,Margin=Padding.Empty };
        var heading=new Panel { Dock=DockStyle.Top,Height=108,BackColor=paper };
        center.Controls.Add(heading);
        count=L(heading,"",small,muted,24,68,300,27);
        manageButton=B(heading,"批量管理",false,136,18,116,42);
        import=B(heading,"导入照片",true,16,18,112,42);
        import.Click += (s,e) => Import();
        manageButton.Click += (s,e) => ManageDialog();
        editButton=B(heading,"修改显示效果",false,260,18,144,42);
        editButton.Click += (s,e) => EditDialog();
        deleteOne=B(heading,"删除",false,412,18,70,42);
        deleteOne.Destructive=true;
        deleteOne.Click += (s,e) => DeleteSelectedPhoto();
        photos.Dock=DockStyle.Fill; photos.AutoScroll=true; photos.WrapContents=true;
        photos.Padding=new Padding(23,8,12,20); photos.BackColor=paper;
        photos.AllowDrop=true;
        photos.DragEnter += (s,e) => e.Effect=e.Data.GetDataPresent(typeof(string))?
            DragDropEffects.Move:DragDropEffects.None;
        photos.DragDrop += (s,e) => DropPhoto(e,null);
        center.Controls.Add(photos); photos.BringToFront();
        albumColumns=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,
            BackColor=bg,Margin=Padding.Empty,Padding=Padding.Empty };
        albumColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        albumColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,16));
        albumColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,340));
        albumColumns.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        albumColumns.Controls.Add(center,0,0);
        albumColumns.Controls.Add(right,2,0);
        gallery.Controls.Add(albumColumns);
        overview.Dock=DockStyle.Fill; overview.BackColor=bg;
        var overviewHeading=new Panel { Dock=DockStyle.Top,Height=310,BackColor=bg };
        var statusCard=new CardPanel { Left=20,Top=7,Height=278,BackColor=paper };
        var planCard=new CardPanel { Top=7,Height=278,BackColor=paper };
        overviewHeading.Controls.Add(statusCard); overviewHeading.Controls.Add(planCard);
        overviewHeading.Resize += (s,e) => {
            int width=Math.Max(430,(overviewHeading.Width-60)/2);
            statusCard.Width=width;
            planCard.Left=statusCard.Right+20;
            planCard.Width=Math.Max(360,overviewHeading.Width-planCard.Left-20);
        };
        L(statusCard,"当前相框状态",section,ink,22,14,360,44);
        currentFrameImage=new PictureBox { Left=22,Top=66,Width=132,Height=159,
            BackColor=Color.FromArgb(242,244,246),SizeMode=PictureBoxSizeMode.Zoom };
        statusCard.Controls.Add(currentFrameImage);
        currentFrameHint=L(statusCard,"相框未连接，无法确认当前画面。",small,muted,
            169,68,285,54);
        homeNext=B(statusCard,"下一张",false,169,165,90,37);
        homePause=B(statusCard,"暂停轮播",false,270,165,105,37);
        homeClear=B(statusCard,"清除屏幕",false,169,213,112,37);
        homeNext.Click += async (s,e) => await HomeNext();
        homePause.Click += async (s,e) => await HomePause();
        homeClear.Click += async (s,e) => await HomeClear();
        L(planCard,"播放计划",section,ink,24,16,300,44);
        L(planCard,"小熊准备改造它的相册。",small,muted,26,68,360,32);
        L(planCard,"选择画集、间隔和每天的播放时段。",small,muted,26,112,360,28);
        overviewPlan=B(planCard,"修改",false,24,204,112,38);
        overviewPlan.Click += (s,e) => PlaybackDialog();
        overviewList.Dock=DockStyle.Fill;
        overviewList.FlowDirection=FlowDirection.TopDown;
        overviewList.WrapContents=false; overviewList.AutoScroll=true;
        overviewList.Padding=new Padding(20,2,20,20);
        overviewList.BackColor=bg;
        overview.Controls.Add(overviewList);
        overview.Controls.Add(overviewHeading);
        overviewList.Resize += (s,e) => {
            foreach(Control row in overviewList.Controls)
                row.Width=Math.Max(420,overviewList.ClientSize.Width-62);
            LayoutAlbumPreviews();
        };
        gallery.Controls.Add(overview);
    }
    void BuildDevice()
    {
        var card=new CardPanel { Left=20,Top=4,Width=850,Height=181,BackColor=paper };
        device.Controls.Add(card);
        ip=new TextBox(); // Internal address; never shown to the user.
        L(card,"相框连接",section,ink,28,19,450,44);
        networkStatus=L(card,"局域网：正在寻找相框…",small,muted,30,67,625,27);
        connect=B(card,"重新查找",false,682,31,130,38);
        connect.Click += async (s,e) => await Connect(true);
        deviceStatus=L(card,"正在寻找相框",small,muted,30,108,500,30);
        storageDetails=L(card,"存储空间：连接后检测",small,muted,30,140,400,27);
        deviceDetails=L(card,"尚无播放状态",small,muted,440,140,370,27);
        B(card,"查看存储空间",false,670,99,142,36).Click += async (s,e) => {
            if(!connected) { Notice("请先连接相框。",true); return; }
            try { FrameStorage space=await Task.Run(() => FrameClient.GetStorage(ip.Text.Trim()));
                storageDetails.Text=(space.Sd?"SD 卡":"内部存储")+"：可用 "+
                    (space.FreeBytes/1048576.0).ToString("0.0")+" / "+
                    (space.TotalBytes/1048576.0).ToString("0.0")+" MB"; }
            catch(Exception ex) { storageDetails.Text="存储空间：检测失败";
                Notice("检测空间失败："+Explain(ex),true); }
        };
        var wifi=new CardPanel { Left=20,Top=202,Width=850,Height=290,BackColor=paper };
        device.Controls.Add(wifi);
        L(wifi,"连接 Wi-Fi",section,ink,28,18,470,45);
        L(wifi,"已连接过的 Wi-Fi 会由相框记住；如需更换，可搜索并选择其他网络。",small,muted,30,60,750,27);
        scan=B(wifi,"搜索附近 Wi-Fi",false,646,18,166,38);
        scan.Click += async (s,e) => await ScanNetworks();
        L(wifi,"选择 Wi-Fi",small,muted,30,108,320,24);
        network=new ComboBox { Left=30,Top=138,Width=320,DropDownStyle=ComboBoxStyle.DropDownList,Font=body };
        network.Enabled=false; wifi.Controls.Add(network);
        network.SelectedIndexChanged += (s,e) => {
            var chosen=network.SelectedItem as WifiNetwork;
            password.Clear(); password.Enabled=chosen!=null && chosen.RequiresPassword;
            UpdateButtons();
        };
        L(wifi,"Wi-Fi 密码",small,muted,370,108,300,24);
        password=new TextBox { Left=370,Top=138,Width=305,Font=body,UseSystemPasswordChar=true };
        password.Enabled=false;
        wifi.Controls.Add(password);
        configure=B(wifi,"连接 Wi-Fi",true,30,207,170,40);
        configure.Click += async (s,e) => await ConfigureWifi();
        L(wifi,"密码只发送给相框，不保存在电脑。",small,muted,218,213,455,30);
        var bluetooth=new CardPanel { Left=20,Top=512,Width=850,Height=145,BackColor=paper };
        device.Controls.Add(bluetooth);
        L(bluetooth,"蓝牙连接",section,ink,28,17,450,43);
        L(bluetooth,"Android 手机安装“小熊画集传图”后，首次配对一次即可。",small,muted,30,62,750,27);
        L(bluetooth,"在手机相册中点“分享”即可临时展示照片 2 分钟。",small,muted,30,96,750,27);
    }
    void BuildPomodoro()
    {
        pomodoro.Dock=DockStyle.Fill; pomodoro.BackColor=bg;
        var card=new CardPanel { Left=20,Top=4,Width=850,Height=590,BackColor=paper };
        pomodoro.Controls.Add(card);
        pomoStage=L(card,"准备开始",small,muted,34,30,500,30);
        pomoClock=L(card,"25:00",new Font("Georgia",76,FontStyle.Regular,GraphicsUnit.Pixel),
            ink,30,68,480,110);
        pomoProgress=L(card,"完成 0 / 4 轮",small,muted,34,183,470,29);
        var start=B(card,"开始专注",true,32,238,146,43);
        pomoPause=B(card,"暂停",false,191,238,100,43);
        var stop=B(card,"停止",false,303,238,100,43);
        start.Click += async (s,e) => await PomodoroAction(1);
        pomoPause.Click += async (s,e) => await PomodoroAction(pomoPaused?3:2);
        stop.Click += async (s,e) => await PomodoroAction(0);
        card.Paint += (s,e) => e.Graphics.DrawLine(new Pen(line),31,337,813,337);
        L(card,"每轮专注",small,ink,32,361,165,30);
        L(card,"休息",small,ink,235,361,150,30);
        L(card,"轮数（0 为不限）",small,ink,438,361,245,30);
        pomoFocus=new NumericUpDown { Left=32,Top=400,Width=150,Minimum=1,
            Maximum=180,Value=25,Font=body };
        pomoRest=new NumericUpDown { Left=235,Top=400,Width=150,Minimum=1,
            Maximum=60,Value=5,Font=body };
        pomoCycles=new NumericUpDown { Left=438,Top=400,Width=150,Minimum=0,
            Maximum=12,Value=4,Font=body };
        card.Controls.Add(pomoFocus); card.Controls.Add(pomoRest);
        card.Controls.Add(pomoCycles);
        L(card,"分钟",small,muted,186,401,44,28);
        L(card,"分钟",small,muted,389,401,44,28);
        B(card,"25 / 5",false,32,462,108,36).Click += (s,e) => {
            pomoFocus.Value=25; pomoRest.Value=5; };
        B(card,"45 / 10",false,151,462,116,36).Click += (s,e) => {
            pomoFocus.Value=45; pomoRest.Value=10; };
        L(card,"提示音量",small,ink,438,465,100,28);
        pomoVolume=new NumericUpDown { Left=544,Top=462,Width=70,Minimum=0,
            Maximum=100,Value=45,Font=body };
        card.Controls.Add(pomoVolume);
        B(card,"试听提示音",false,633,398,179,37).Click += async (s,e) =>
            await PomodoroAction(5);
        B(card,"保存设置",false,672,462,140,37).Click += async (s,e) =>
            await PomodoroAction(4);
        pomoHint=L(card,"到点后，相框喇叭会播放吉他提示音。",small,
            muted,32,547,755,28);
    }

    void BuildMaster()
    {
        other.Dock=DockStyle.Fill; other.BackColor=bg;
        var updateCard=new CardPanel { Left=20,Top=4,Width=850,Height=132,
            BackColor=paper };
        other.Controls.Add(updateCard);
        L(updateCard,"软件更新",section,ink,28,16,500,42);
        updateStatus=L(updateCard,"当前版本 "+AppUpdate.CurrentVersion,small,muted,
            30,62,620,30);
        updateButton=B(updateCard,"刷新检查",false,674,45,140,40);
        updateButton.Click += async (s,e) => await CheckAppUpdate();
        L(updateCard,"发现新版本后自动下载并校验；需要升级相框固件时会提示连接 USB。",
            small,muted,30,98,790,25);
        masterCard=new CardPanel { Left=20,Top=154,Width=850,Height=116,
            BackColor=paper };
        other.Controls.Add(masterCard);
        var cat=new PictureBox { Left=27,Top=15,Width=58,Height=85,
            BackColor=paper,SizeMode=PictureBoxSizeMode.Zoom,Image=catMasterImage };
        masterCard.Controls.Add(cat);
        L(masterCard,"小猫Master模式",section,ink,97,18,500,45);
        masterPrompt=L(masterCard,"输入神秘咒语，召唤小猫之力。",small,muted,
            99,64,560,28);
        masterEntry=B(masterCard,"解锁",false,685,29,126,38);
        masterEntry.Click += (s,e) => {
            if(masterActive) CloseMaster(); else OpenMaster(); };
        masterOptions=new Panel { Left=0,Top=110,Width=850,Height=450,
            BackColor=paper,Visible=false };
        masterCard.Controls.Add(masterOptions);
        L(masterOptions,"画廊欢迎语",section,ink,30,12,500,46);
        L(masterOptions,"进入照片画廊时，从勾选的句子中随机显示一句。",small,muted,
            32,59,740,30);
        greetingChecks=new CheckBox[greetings.Length];
        for(int i=0;i<greetings.Length;i++) {
            var choice=new CheckBox { Left=34,Top=105+i*65,Width=760,Height=46,
                Text=greetings[i],Checked=greetingEnabled[i],Font=body,
                BackColor=paper,ForeColor=ink,Cursor=Cursors.Hand };
            masterOptions.Controls.Add(choice); greetingChecks[i]=choice;
        }
        B(masterOptions,"保存欢迎语",true,34,379,160,42).Click += (s,e) => SaveGreetings();
        B(masterOptions,"全部启用",false,206,379,130,42).Click += (s,e) => {
            foreach(CheckBox choice in greetingChecks) choice.Checked=true;
        };
        masterHint=L(masterOptions,"退出应用后，小猫Master模式会自动锁定。",small,muted,
            350,384,450,28);
    }

    async Task CheckAppUpdate()
    {
        updateButton.Enabled=false;
        updateStatus.Text="正在检查更新…";
        try {
            UpdateManifest manifest=await Task.Run(() => AppUpdate.Check());
            if(!AppUpdate.IsNewer(manifest)) {
                updateStatus.Text="已是最新版本（"+AppUpdate.CurrentVersion+"）";
                return;
            }
            updateStatus.Text="发现 "+manifest.version+"，正在下载并校验…";
            string downloaded=await Task.Run(() => AppUpdate.Download(manifest));
            updateStatus.Text="新版 "+manifest.version+" 已下载并通过校验。";
            string firmwareNote=manifest.firmware_usb_required?
                "\n此版本还需更新相框固件。安装桌面程序后，请连接相框的 DEBUG/TTL USB-C 刷入对应固件。":"";
            if(MessageBox.Show(this,"新版本已下载。现在关闭软件并安装吗？"+firmwareNote,
                "小熊画集更新",MessageBoxButtons.YesNo,MessageBoxIcon.Information)==DialogResult.Yes) {
                AppUpdate.Install(downloaded);
                Close();
            }
        } catch(Exception ex) { updateStatus.Text="更新失败："+Explain(ex); }
        finally { if(!IsDisposed) updateButton.Enabled=true; }
    }

    void LoadGreetings()
    {
        try {
            if(!File.Exists(greetingFile)) return;
            bool[] saved=new bool[greetings.Length];
            foreach(string line in File.ReadAllLines(greetingFile)) {
                int index;
                if(Int32.TryParse(line,out index) && index>=0 && index<saved.Length)
                    saved[index]=true;
            }
            if(saved.Any(x => x)) Array.Copy(saved,greetingEnabled,saved.Length);
        } catch(IOException) { }
    }

    string NextGreeting()
    {
        int[] choices=Enumerable.Range(0,greetings.Length)
            .Where(i => greetingEnabled[i]).ToArray();
        if(choices.Length==0) return greetings[0];
        return greetings[choices[greetingRandom.Next(choices.Length)]];
    }

    void SaveGreetings()
    {
        if(!greetingChecks.Any(x => x.Checked)) {
            masterHint.Text="请至少保留一句欢迎语。"; return;
        }
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(greetingFile));
            string[] choices=Enumerable.Range(0,greetings.Length)
                .Where(i => greetingChecks[i].Checked).Select(i => i.ToString()).ToArray();
            File.WriteAllLines(greetingFile,choices);
            for(int i=0;i<greetingEnabled.Length;i++)
                greetingEnabled[i]=greetingChecks[i].Checked;
            masterHint.Text="已保存。下次进入照片画廊时生效。";
        } catch(IOException ex) { masterHint.Text="保存失败："+ex.Message; }
    }

    void OpenMaster()
    {
        if(!masterUnlocked) {
            using(var dialog=new Form { Text="小猫Master模式",ClientSize=new Size(420,210),
                StartPosition=FormStartPosition.CenterParent,BackColor=bg,
                FormBorderStyle=FormBorderStyle.FixedDialog,
                MaximizeBox=false,MinimizeBox=false }) {
                L(dialog,"请输入四位字母密码🐈",section,ink,24,20,370,45);
                var input=new TextBox { Left=25,Top=83,Width=365,Font=body,
                    MaxLength=4,UseSystemPasswordChar=true };
                dialog.Controls.Add(input);
                var error=L(dialog,"",small,Color.FromArgb(171,65,58),25,122,365,25);
                var confirm=B(dialog,"解锁",true,270,160,120,36);
                confirm.Click += (s,e) => {
                    if(input.Text=="yimi") {
                        masterUnlocked=true; dialog.DialogResult=DialogResult.OK;
                        dialog.Close();
                    } else { error.Text="密码不正确，请重试。";
                        input.SelectAll(); input.Focus(); }
                };
                dialog.AcceptButton=confirm;
                dialog.Shown += (s,e) => input.Focus();
                if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            }
        }
        masterCard.Height=570;
        masterOptions.Visible=true;
        masterActive=true;
        masterEntry.Text="关闭";
        masterPrompt.Text="有了小猫的世界是彩色的！小猫爱你喵喵喵！";
        RefreshBranding();
        other.ScrollControlIntoView(masterCard);
    }
    void CloseMaster()
    {
        masterActive=false;
        masterCard.Height=116;
        masterOptions.Visible=false;
        masterEntry.Text="开启";
        masterPrompt.Text="输入神秘咒语，召唤小猫之力。";
        RefreshBranding();
    }

    void RenderPomodoroClock()
    {
        int seconds=pomoRemaining;
        pomoClock.Text=(seconds/60).ToString("00")+":"+(seconds%60).ToString("00");
    }

    async Task PomodoroAction(int action)
    {
        if(!connected) { pomoHint.Text="请先在“设备与 Wi-Fi”中连接相框。"; return; }
        try {
            string address=ip.Text.Trim();
            int focus=(int)pomoFocus.Value,rest=(int)pomoRest.Value,
                cycles=(int)pomoCycles.Value,volume=(int)pomoVolume.Value;
            await Task.Run(() => FrameClient.ControlPomodoro(address,action,
                focus,rest,cycles,volume));
            FrameStatus state=await Task.Run(() => FrameClient.GetStatus(address));
            ShowDeviceStatus(state);
            pomoHint.Text=action==1?"已在相框上开始计时。":
                action==0?"计时已停止。":action==2?"计时已暂停。":
                action==3?"计时已继续。":action==5?"正在试听吉他提示音…":
                "设置已保存到相框。";
            if(action==5) { await Task.Delay(7000);
                pomoHint.Text="试听结束，可以再次试听。"; }
        } catch(Exception ex) { pomoHint.Text="操作失败："+Explain(ex); }
    }
    void Page(PageMode mode)
    {
        pageMode=mode;
        bool inGallery=mode==PageMode.Overview || mode==PageMode.Album;
        device.Visible=mode==PageMode.Device;
        other.Visible=mode==PageMode.Other;
        pomodoro.Visible=mode==PageMode.Pomodoro;
        music.Visible=mode==PageMode.Music;
        gallery.Visible=inGallery;
        overview.Visible=mode==PageMode.Overview;
        pageHeading.Text=mode==PageMode.Device?"设备与 Wi-Fi":
            mode==PageMode.Other?"其他设置":
            mode==PageMode.Pomodoro?"番茄钟":
            mode==PageMode.Music?"音乐播放":
            mode==PageMode.Overview?"照片画廊":currentAlbum;
        pageSummary.Text=mode==PageMode.Device?"连接相框并配置网络":
            mode==PageMode.Other?"小猫正在这里等你。":
            mode==PageMode.Pomodoro?"🚶‍♂️不如起身走走，并窥伺一下其他人的屏幕？":
            mode==PageMode.Music?"🎧听小猫唱段山猫歌。":
            mode==PageMode.Overview?NextGreeting():
            mode==PageMode.Album?store.Photos(currentAlbum).Length+" 张照片":"";
        albumRename.Visible=mode==PageMode.Album && currentAlbum!=GalleryStore.FavoriteAlbum;
        if(albumRename.Visible) {
            int width=TextRenderer.MeasureText(currentAlbum,title).Width;
            albumRename.Left=Math.Min(pageHeading.Left+width+8,
                Math.Max(320,ClientSize.Width-380));
        }
        import.Visible=mode==PageMode.Album && currentAlbum!=GalleryStore.FavoriteAlbum;
        deleteOne.Visible=mode==PageMode.Album;
        galleryNav.Selected=mode==PageMode.Overview;
        pomodoroNav.Selected=mode==PageMode.Pomodoro;
        musicNav.Selected=mode==PageMode.Music;
        deviceNav.Selected=mode==PageMode.Device;
        otherNav.Selected=mode==PageMode.Other;
        galleryNav.Invalidate(); pomodoroNav.Invalidate(); musicNav.Invalidate();
        deviceNav.Invalidate(); otherNav.Invalidate();
        foreach(Control row in albums.Controls) {
            var button=row.Controls.OfType<SoftButton>().FirstOrDefault(x => x.Name=="album-open");
            if(button!=null) { button.Selected=mode==PageMode.Album &&
                String.Equals((string)button.Tag,currentAlbum,StringComparison.Ordinal);
                button.Invalidate(); }
        }
        if(mode==PageMode.Device) device.BringToFront();
        else if(mode==PageMode.Other) other.BringToFront();
        else if(mode==PageMode.Pomodoro) pomodoro.BringToFront();
        else if(mode==PageMode.Music) music.BringToFront();
        else {
            gallery.BringToFront();
            if(mode==PageMode.Overview) overview.BringToFront();
            else albumColumns.BringToFront();
        }
        if(mode==PageMode.Music && refreshMusic!=null) {
            Task check=refreshMusic();
        }
    }
    void RefreshAlbums()
    {
        albums.Controls.Clear();
        foreach(string name in store.Albums())
        {
            string selected=name;
            var row=new Panel { Width=182,Height=42,BackColor=paper,
                Margin=new Padding(2,2,2,2) };
            albums.Controls.Add(row);
            var b=B(row,name==GalleryStore.FavoriteAlbum?name:"☰  "+name,false,0,1,182,38);
            b.Name="album-open"; b.Tag=name;
            b.TextAlign=ContentAlignment.MiddleLeft;
            b.Selected=pageMode==PageMode.Album && name==currentAlbum;
            bool dragged=false;
            b.Click += (s,e) => { if(!dragged) ShowAlbum(selected); dragged=false; };
            if(name!=GalleryStore.FavoriteAlbum) {
                Point startDrag=Point.Empty;
                b.MouseDown += (s,e) => startDrag=e.Location;
                b.MouseMove += (s,e) => {
                    if(e.Button==MouseButtons.Left &&
                        (Math.Abs(e.X-startDrag.X)>6 || Math.Abs(e.Y-startDrag.Y)>6)) {
                        dragged=true;
                        b.DragHighlighted=true; b.Invalidate();
                        b.DoDragDrop(selected,DragDropEffects.Move);
                        b.DragHighlighted=false; b.Invalidate();
                    }
                };
                row.AllowDrop=true;
                DragEventHandler enter=(s,e) => {
                    string moving=e.Data.GetData(typeof(string)) as string;
                    e.Effect=moving!=null && moving!=selected?
                        DragDropEffects.Move:DragDropEffects.None;
                    b.DragHighlighted=e.Effect==DragDropEffects.Move; b.Invalidate();
                };
                EventHandler leave=(s,e) => { b.DragHighlighted=false; b.Invalidate(); };
                DragEventHandler drop=(s,e) => {
                    b.DragHighlighted=false; b.Invalidate();
                    string moving=e.Data.GetData(typeof(string)) as string;
                    if(moving==null || moving==selected) return;
                    store.ReorderAlbum(moving,selected); RefreshAlbums(); Page(pageMode);
                };
                foreach(Control target in new Control[] { row,b }) {
                    target.AllowDrop=true;
                    target.DragEnter += enter;
                    target.DragOver += enter;
                    target.DragLeave += leave;
                    target.DragDrop += drop;
                }
            }
        }
        albums.Height=Math.Max(112,albums.Controls.Count*46);
        int toolTop=albums.Bottom+21;
        sidebarToolsLabel.Top=toolTop;
        pomodoroNav.Top=toolTop+35;
        musicNav.Top=toolTop+85;
        int settingsTop=musicNav.Bottom+22;
        sidebarSettingsLabel.Top=settingsTop;
        deviceNav.Top=settingsTop+35;
        otherNav.Top=deviceNav.Bottom+7;
        RefreshPhotos();
        RefreshAlbumOverview();
    }
    void ShowAlbum(string album)
    {
        if(pageMode==PageMode.Album && currentAlbum==album) return;
        currentAlbum=album;
        ClearSelection();
        RefreshPhotos();
        Page(PageMode.Album);
    }
    void RefreshAlbumOverview()
    {
        foreach(Control c in overviewList.Controls)
            foreach(PictureBox box in c.Controls.OfType<FlowLayoutPanel>()
                .SelectMany(panel => panel.Controls.OfType<Panel>())
                .SelectMany(tile => tile.Controls.OfType<PictureBox>()))
                if(box.Image!=null) box.Image.Dispose();
        overviewList.Controls.Clear();
        foreach(string album in store.Albums()) {
            string selected=album;
            string[] items=store.Photos(album);
            var row=new Panel { Width=Math.Max(420,overviewList.ClientSize.Width-62),
                Height=248,BackColor=bg,Margin=new Padding(0,0,0,18),Cursor=Cursors.Hand,
                Tag=album };
            row.Paint += (s,e) => e.Graphics.DrawLine(new Pen(line),4,row.Height-1,
                row.Width-4,row.Height-1);
            var name=L(row,album,section,ink,5,3,500,40);
            name.AutoEllipsis=true; name.Cursor=Cursors.Hand;
            name.Width=Math.Min(500,TextRenderer.MeasureText(album,section).Width+12);
            var detail=L(row,items.Length==0?"尚无照片":items.Length+" 张照片",
                small,muted,name.Right+8,9,220,28);
            detail.Cursor=Cursors.Hand;
            var open=B(row,"查看更多",false,row.Width-130,5,116,35);
            open.Name="see-more";
            open.Anchor=AnchorStyles.Right|AnchorStyles.Top;
            var strip=new FlowLayoutPanel { Left=5,Top=54,Width=row.Width-10,
                Height=177,BackColor=bg,WrapContents=false,AutoScroll=false,
                Name="photo-strip" };
            row.Controls.Add(strip);
            Action enter=() => ShowAlbum(selected);
            row.Click += (s,e) => enter();
            name.Click += (s,e) => enter();
            detail.Click += (s,e) => enter();
            open.Click += (s,e) => enter();
            overviewList.Controls.Add(row);
        }
        LayoutAlbumPreviews();
        if(masterActive) MakeBackgroundTransparent(overviewList);
    }

    void LayoutAlbumPreviews()
    {
        foreach(Control row in overviewList.Controls) {
            var strip=row.Controls.OfType<FlowLayoutPanel>()
                .FirstOrDefault(x => x.Name=="photo-strip");
            var more=row.Controls.OfType<SoftButton>()
                .FirstOrDefault(x => x.Name=="see-more");
            if(strip==null || more==null) continue;
            strip.Width=Math.Max(300,row.Width-10);
            string[] items=store.Photos((string)row.Tag);
            const int tileWidth=194;
            int capacity=Math.Max(1,strip.ClientSize.Width/tileWidth);
            more.Visible=items.Length>capacity;
            if((int?)strip.Tag==capacity) continue;
            foreach(PictureBox box in strip.Controls.OfType<Panel>()
                .SelectMany(tile => tile.Controls.OfType<PictureBox>()))
                if(box.Image!=null) box.Image.Dispose();
            strip.Controls.Clear();
            strip.Tag=capacity;
            if(items.Length==0) {
                L(strip,"还没有照片，打开画集即可导入。",small,muted,0,0,400,50);
                continue;
            }
            string album=(string)row.Tag;
            foreach(string path in items.Take(capacity)) {
                var tile=new Panel { Width=184,Height=171,BackColor=bg,
                    Margin=new Padding(0,0,10,0),Cursor=Cursors.Hand };
                var box=new PictureBox { Left=0,Top=0,Width=184,Height=137,
                    SizeMode=PictureBoxSizeMode.Zoom,
                    BackColor=Color.FromArgb(247,248,250),Cursor=Cursors.Hand };
                try { box.Image=Thumbnail(path,184,137); } catch { }
                tile.Controls.Add(box);
                var caption=L(tile,Path.GetFileNameWithoutExtension(path),small,ink,
                    0,140,184,27);
                caption.AutoEllipsis=true; caption.Cursor=Cursors.Hand;
                Action enter=() => ShowAlbum(album);
                tile.Click += (s,e) => enter();
                box.Click += (s,e) => enter();
                caption.Click += (s,e) => enter();
                strip.Controls.Add(tile);
            }
        }
    }
    void ClearCards()
    {
        foreach(Control c in photos.Controls)
            foreach(PictureBox box in c.Controls.OfType<PictureBox>())
                if(box.Image!=null) box.Image.Dispose();
        photos.Controls.Clear();
    }
    void RefreshPhotos()
    {
        ClearCards();
        string[] list=store.Photos(currentAlbum);
        count.Text="长按拖拽顺序";
        if(pageMode==PageMode.Album) pageSummary.Text=list.Length+" 张照片";
        if(list.Length==0)
        {
            var empty=new CardPanel { Width=420,Height=230,Margin=new Padding(11,74,0,0),
                BackColor=Color.FromArgb(251,252,253) };
            L(empty,"画集里还没有照片",section,ink,30,43,360,45);
            L(empty,currentAlbum==GalleryStore.FavoriteAlbum?
                "给其他画集里的照片点亮星星，它会出现在这里。":
                "导入照片后，可以预览它在六色屏上的样子。",
                small,muted,32,99,360,55);
            if(currentAlbum!=GalleryStore.FavoriteAlbum)
                B(empty,"导入照片",true,31,165,120,38).Click += (s,e) => Import();
            photos.Controls.Add(empty);
        }
        foreach(string path in list)
        {
            var card=new CardPanel { Width=176,Height=246,Margin=new Padding(9,8,9,12),
                BackColor=path==currentPhoto?Color.FromArgb(255,246,239):paper,
                Cursor=Cursors.Hand,AllowDrop=true };
            var box=new PictureBox { Left=10,Top=10,Width=156,Height=196,
                SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(244,245,247),
                Cursor=Cursors.Hand };
            try { box.Image=Thumbnail(path,156,196); }
            catch { box.BackColor=Color.FromArgb(238,240,243); }
            card.Controls.Add(box);
            var label=L(card,(store.IsFavorite(currentAlbum,path)?"★  ":"")+
                Path.GetFileNameWithoutExtension(path),small,ink,10,211,156,25);
            label.AutoEllipsis=true; label.Cursor=Cursors.Hand;
            var star=B(card,store.IsFavorite(currentAlbum,path)?"★":"☆",false,134,13,31,31);
            star.Visible=false;
            Action showStar=() => { star.Visible=true; star.BringToFront(); };
            Action hideStar=() => {
                if(!card.RectangleToScreen(card.ClientRectangle).Contains(Cursor.Position))
                    star.Visible=false;
            };
            foreach(Control hover in new Control[] { card,box,label,star }) {
                hover.MouseEnter += (s,e) => showStar();
                hover.MouseLeave += (s,e) => hideStar();
            }
            star.Click += (s,e) => {
                try { store.SetFavorite(currentAlbum,path,!store.IsFavorite(currentAlbum,path));
                    RefreshPhotos(); RefreshAlbumOverview(); }
                catch(Exception ex) { Notice("收藏失败："+ex.Message,true); }
            };
            card.Click += async (s,e) => await Select(path);
            box.Click += async (s,e) => await Select(path);
            label.Click += async (s,e) => await Select(path);
            var menu=PhotoMenu(path);
            card.ContextMenuStrip=menu; box.ContextMenuStrip=menu; label.ContextMenuStrip=menu;
            foreach(Control drag in new Control[] { card,box,label }) {
                drag.MouseDown += (s,e) => dragStart=e.Location;
                drag.MouseMove += (s,e) => {
                    if(e.Button==MouseButtons.Left &&
                       (Math.Abs(e.X-dragStart.X)>7 || Math.Abs(e.Y-dragStart.Y)>7))
                        drag.DoDragDrop(path,DragDropEffects.Move);
                };
            }
            card.DragEnter += (s,e) => e.Effect=e.Data.GetDataPresent(typeof(string))?
                DragDropEffects.Move:DragDropEffects.None;
            card.DragDrop += (s,e) => DropPhoto(e,path);
            box.AllowDrop=true;
            box.DragEnter += (s,e) => e.Effect=e.Data.GetDataPresent(typeof(string))?
                DragDropEffects.Move:DragDropEffects.None;
            box.DragDrop += (s,e) => DropPhoto(e,path);
            photos.Controls.Add(card);
        }
    }
    Bitmap Thumbnail(string path,int w,int h)
    {
        string key=path+"|"+w+"|"+h+"|"+File.GetLastWriteTimeUtc(path).Ticks;
        Bitmap cached;
        if(thumbnailCache.TryGetValue(key,out cached)) return new Bitmap(cached);
        using(var source=Image.FromFile(path))
        {
            var result=new Bitmap(w,h);
            using(Graphics g=Graphics.FromImage(result))
            {
                g.Clear(Color.FromArgb(244,245,247));
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                float scale=Math.Min((float)w/source.Width,(float)h/source.Height);
                float width=source.Width*scale, height=source.Height*scale;
                g.DrawImage(source,(w-width)/2,(h-height)/2,width,height);
            }
            if(thumbnailCache.Count>=100) {
                foreach(Bitmap old in thumbnailCache.Values) old.Dispose();
                thumbnailCache.Clear();
            }
            thumbnailCache[key]=new Bitmap(result);
            return result;
        }
    }
    ContextMenuStrip PhotoMenu(string path)
    {
        var menu=new ContextMenuStrip();
        var add=new ToolStripMenuItem("加入其他画集");
        foreach(string name in store.Albums().Where(x => x!=currentAlbum &&
            x!=GalleryStore.FavoriteAlbum)) {
            string target=name;
            add.DropDownItems.Add(name,null,(s,e) => {
                try { store.CopyToAlbum(currentAlbum,path,target);
                    Notice("已加入「"+target+"」。",false); }
                catch(Exception ex) { Notice(ex.Message,true); }
            });
        }
        add.Enabled=add.DropDownItems.Count>0;
        menu.Items.Add(add);
        return menu;
    }
    void DropPhoto(DragEventArgs e,string before)
    {
        string moving=e.Data.GetData(typeof(string)) as string;
        if(moving==null || moving==before) return;
        try { store.Reorder(currentAlbum,moving,before); RefreshPhotos();
            Notice("照片顺序已更新。",false); }
        catch(Exception ex) { Notice(ex.Message,true); }
    }
    async void EditDialog()
    {
        if(currentPhoto==null) { Notice("请先选择一张照片。",true); return; }
        string path=currentPhoto;
        FrameEdit edit=FrameEdit.Load(path);
        using(var d=new Form { Text="显示编辑",ClientSize=new Size(740,560),
            StartPosition=FormStartPosition.CenterParent,BackColor=bg,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false })
        {
            L(d,"调整画面",section,ink,25,18,450,43);
            L(d,"把主体移到安全区域，避免裁掉重要部分。",small,muted,27,62,480,28);
            L(d,"旋转",small,ink,28,115,160,26);
            var rotation=new ComboBox { Left=28,Top=144,Width=180,DropDownStyle=ComboBoxStyle.DropDownList,Font=body };
            rotation.Items.AddRange(new object[] { "不旋转", "顺时针 90°", "180°", "逆时针 90°" });
            rotation.SelectedIndex=((edit.Rotation/90)%4+4)%4; d.Controls.Add(rotation);
            L(d,"放大与裁剪",small,ink,28,197,270,28);
            var zoom=new TrackBar { Left=25,Top=229,Width=315,Minimum=100,Maximum=200,
                TickFrequency=25,Value=edit.Zoom }; d.Controls.Add(zoom);
            L(d,"主体水平位置",small,ink,28,290,270,28);
            var focusX=new TrackBar { Left=25,Top=322,Width=315,Minimum=0,Maximum=100,
                TickFrequency=25,Value=edit.FocusX }; d.Controls.Add(focusX);
            L(d,"主体垂直位置",small,ink,28,376,270,36);
            var focusY=new TrackBar { Left=25,Top=413,Width=315,Minimum=0,Maximum=100,
                TickFrequency=25,Value=edit.FocusY }; d.Controls.Add(focusY);
            var canvas=new PictureBox { Left=405,Top=106,Width=278,Height=370,
                BackColor=paper,SizeMode=PictureBoxSizeMode.Zoom,BorderStyle=BorderStyle.FixedSingle };
            d.Controls.Add(canvas);
            var hint=L(d,"正在生成六色预览…",small,muted,404,481,270,26);
            Func<FrameEdit> read=() => new FrameEdit { Rotation=rotation.SelectedIndex*90,
                Zoom=zoom.Value,FocusX=focusX.Value,FocusY=focusY.Value,
                ShowDate=false,DateOnRight=true };
            var apply=B(d,"保存并应用",true,549,520,134,34);
            bool previewing=false;
            d.FormClosing += (s,e) => { if(previewing) e.Cancel=true; };
            int previewVersion=0;
            Func<Task> render=async () => {
                int version=previewVersion;
                previewing=true; apply.Enabled=false;
                hint.Text="正在生成预览…";
                try {
                    FrameEdit chosen=read();
                    FrameEncoder.ColorMode mode=colorMode.SelectedIndex==1 ?
                        FrameEncoder.ColorMode.Atkinson : FrameEncoder.ColorMode.FloydSteinberg;
                    FrameData result=await Task.Run(() => { using(Image source=Image.FromFile(path))
                        return FrameEncoder.Encode(source,chosen,mode); });
                    if(version!=previewVersion || d.IsDisposed) { result.Dispose(); return; }
                    Image old=canvas.Image; canvas.Image=new Bitmap(result.Preview);
                    if(old!=null) old.Dispose(); result.Dispose();
                    hint.Text="这是发送到相框的六色画面";
                }
                catch(Exception ex) { hint.Text="预览失败："+ex.Message; }
                finally { previewing=false; apply.Enabled=true; }
            };
            var debounce=new Timer { Interval=180 };
            debounce.Tick += async (s,e) => { debounce.Stop(); await render(); };
            Action schedule=() => { previewVersion++; debounce.Stop(); debounce.Start(); };
            rotation.SelectedIndexChanged += (s,e) => schedule();
            zoom.ValueChanged += (s,e) => schedule();
            focusX.ValueChanged += (s,e) => schedule();
            focusY.ValueChanged += (s,e) => schedule();
            d.Shown += (s,e) => schedule();
            d.FormClosed += (s,e) => debounce.Dispose();
            apply.DialogResult=DialogResult.OK; d.AcceptButton=apply;
            if(d.ShowDialog(this)==DialogResult.OK) {
                try { read().Save(path); await Select(path); }
                catch(Exception ex) { Notice("保存显示编辑失败："+ex.Message,true); }
            }
            if(canvas.Image!=null) canvas.Image.Dispose();
        }
    }
    void PlaybackDialog()
    {
        {
        var d=new Form { Text="播放计划",ClientSize=new Size(570,570),
            StartPosition=FormStartPosition.CenterParent,BackColor=bg,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false };
            L(d,"在相框上自动轮播",section,ink,25,18,500,42);
            L(d,"选择画集",small,ink,27,108,250,28);
            var choose=new CheckedListBox { Left=27,Top=140,Width=516,Height=130,
                Font=body,BackColor=paper,CheckOnClick=true,BorderStyle=BorderStyle.FixedSingle };
            foreach(string album in store.Albums())
                choose.Items.Add(album,album==currentAlbum);
            d.Controls.Add(choose);
            L(d,"换图间隔",small,ink,27,322,180,27);
            var interval=new NumericUpDown { Left=27,Top=352,Width=120,Font=body,
                Minimum=1,Maximum=1092,Value=5,BackColor=paper };
            d.Controls.Add(interval);
            L(d,"分钟",small,muted,155,352,60,30);
            var shuffle=new CheckBox { Left=232,Top=354,Width=240,Height=30,
                Font=small,BackColor=bg,Text="随机顺序" }; d.Controls.Add(shuffle);
            L(d,"每天播放时段",small,ink,27,403,250,27);
            var start=new NumericUpDown { Left=27,Top=434,Width=70,Minimum=0,
                Maximum=23,Font=body,BackColor=paper }; d.Controls.Add(start);
            L(d,"点 至",small,muted,105,434,75,30);
            var end=new NumericUpDown { Left=177,Top=434,Width=70,Minimum=0,
                Maximum=23,Font=body,BackColor=paper }; d.Controls.Add(end);
            L(d,"点（相同为全天）",small,muted,253,434,250,30);
            var hint=L(d,"",small,muted,27,479,516,28);
            var save=B(d,"应用",true,27,520,148,38);
            save.Click += async (s,e) => {
                if(!connected) { hint.Text="请先在设备页面连接相框。"; return; }
                var selected=choose.CheckedItems.Cast<string>().ToArray();
                var list=selected.SelectMany(album => store.Photos(album))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(list.Length==0) { hint.Text="请选择有可见照片的画集。"; return; }
                if(list.Length>32) { hint.Text="一次最多 32 张，请减少选中的画集。"; return; }
                string address=ip.Text.Trim();
                int chosenInterval=(int)interval.Value*60;
                bool chosenShuffle=shuffle.Checked;
                int chosenStart=(int)start.Value, chosenEnd=(int)end.Value;
                FrameEncoder.ColorMode mode=colorMode.SelectedIndex==1 ?
                    FrameEncoder.ColorMode.Atkinson : FrameEncoder.ColorMode.FloydSteinberg;
                busy=true; save.Enabled=false; UpdateButtons();
                try {
                    await Task.Run(() => {
                        for(int i=0;i<list.Length;i++) {
                            int progress=i+1;
                            BeginInvoke(new Action(() => {
                                if(!d.IsDisposed) hint.Text="正在保存第 "+progress+
                                    " / "+list.Length+" 张到相框…";
                                Notice("后台传输第 "+progress+" / "+list.Length+" 张…",false);
                            }));
                            using(Image source=Image.FromFile(list[i]))
                            using(FrameData data=FrameEncoder.Encode(source,FrameEdit.Load(list[i]),mode))
                                FrameClient.SavePhoto(address,i,data.Payload);
                        }
                        FrameClient.SavePlan(address,list.Length,chosenInterval,
                            chosenShuffle,chosenStart,chosenEnd,true);
                    });
                    if(!d.IsDisposed) hint.Text="已保存 "+list.Length+" 张。相框会独立轮播。";
                    planNames=list.Select(Path.GetFileNameWithoutExtension).ToArray();
                    planPaths=list;
                    planInterval=chosenInterval; planShuffle=chosenShuffle;
                    planStart=chosenStart; planEnd=chosenEnd;
                    try { Directory.CreateDirectory(Path.GetDirectoryName(planNamesFile));
                        File.WriteAllLines(planNamesFile,planNames);
                        File.WriteAllLines(planPathsFile,planPaths);
                        File.WriteAllLines(planOptionsFile,new[] { planInterval.ToString(),
                            planShuffle.ToString(),planStart.ToString(),planEnd.ToString() }); }
                    catch(IOException) { }
                    Notice("播放计划已保存到相框。",false);
                }
                catch(Exception ex) {
                    if(!d.IsDisposed) hint.Text="保存失败："+Explain(ex);
                    Notice("播放计划保存失败："+Explain(ex),true);
                }
                finally { busy=false;
                    if(!d.IsDisposed) save.Enabled=true;
                    UpdateButtons(); }
            };
            d.Show(this);
        }
    }
    void BuildMusic()
    {
        music.Dock=DockStyle.Fill; music.BackColor=bg;
        var card=new CardPanel { Left=20,Top=4,Width=850,Height=554,
            BackColor=paper };
        music.Controls.Add(card);
            L(card,"让相框播放音乐",section,ink,25,18,700,42);
            L(card,"上传 MP3 或 WAV 后，声音由相框 J9 接口上的喇叭发出。",
                small,muted,27,60,516,30);
            L(card,"选择音乐（最大 12 MB）",small,ink,27,106,350,26);
            string chosen=null;
            var name=L(card,"尚未选择文件",small,muted,185,141,580,34);
            var choose=B(card,"选择 MP3 / WAV",false,27,138,145,38);
            choose.Click += (s,e) => {
                using(var picker=new OpenFileDialog { Title="选择要上传到相框的音乐",
                    Filter="音乐|*.mp3;*.wav" }) {
                    if(picker.ShowDialog(this)!=DialogResult.OK) return;
                    chosen=picker.FileName;
                    name.Text=Path.GetFileName(chosen);
                }
            };
            var hint=L(card,"上传后会自动播放；照片仍按原计划轮播。",small,muted,
                27,192,516,30);
            var upload=B(card,"上传并播放",true,27,235,145,40);
            var play=B(card,"播放 / 重头播放",false,27,293,160,38);
            var pause=B(card,"暂停",false,199,293,105,38);
            var stop=B(card,"停止",false,316,293,105,38);
            L(card,"音量",small,ink,27,348,150,27);
            var volume=new TrackBar { Left=75,Top=344,Width=300,Minimum=0,
                Maximum=100,TickFrequency=10,Value=35 }; card.Controls.Add(volume);
            var loop=new CheckBox { Left=400,Top=348,Width=145,Height=30,
                Text="循环播放",Font=small,BackColor=paper }; card.Controls.Add(loop);
            var apply=B(card,"应用音量与循环",false,27,400,180,38);
            var result=L(card,"设备断电再开时，未停止的循环音乐会自动恢复。",
                small,muted,27,451,516,27);
            bool paused=false;
            refreshMusic=async () => {
                if(!connected) { result.Text="请先在设备页面连接相框。"; return; }
                try { FrameStatus state=await Task.Run(() => FrameClient.GetStatus(ip.Text.Trim()));
                    if(music.IsDisposed) return;
                    volume.Value=Math.Max(0,Math.Min(100,state.AudioVolume));
                    loop.Checked=state.AudioLoop; paused=state.AudioPaused;
                    pause.Text=paused?"继续":"暂停";
                    result.Text=state.AudioError==0?
                        state.AudioPlaying?(paused?"相框已暂停":"相框正在播放"):
                            state.AudioAvailable?"音乐已保存在相框":"相框中还没有音乐":
                        "播放失败："+AudioError(state.AudioError); }
                catch(Exception ex) { result.Text=Explain(ex); }
            };
            Func<int,Task> control=async action => {
                if(!connected) { result.Text="请先连接相框。"; return; }
                try { await Task.Run(() => FrameClient.ControlAudio(ip.Text.Trim(),
                    action,volume.Value,loop.Checked));
                    result.Text=action==0?"相框已停止播放":action==2?"相框已暂停":
                        action==4?"音量与循环设置已应用":"相框正在播放";
                    paused=action==2;
                    pause.Text=paused?"继续":"暂停"; }
                catch(Exception ex) { result.Text="操作失败："+Explain(ex); }
            };
            upload.Click += async (s,e) => {
                if(chosen==null) { result.Text="请先选择 MP3 或 WAV 文件。"; return; }
                if(!connected) { result.Text="请先连接相框。"; return; }
                string file=chosen,address=ip.Text.Trim();
                int level=volume.Value; bool repeat=loop.Checked;
                busy=true; UpdateButtons();
                upload.Enabled=false; play.Enabled=false; pause.Enabled=false;
                stop.Enabled=false; hint.Text="正在上传音乐到相框，请稍候…";
                try {
                    await Task.Run(() => {
                        FrameClient.UploadAudio(address,file);
                        FrameClient.ControlAudio(address,1,level,repeat);
                    });
                    hint.Text="已上传 "+Path.GetFileName(file)+"。";
                    result.Text="相框正在播放；电脑关闭后仍可继续。";
                    Notice("音乐已上传并开始播放。",false);
                }
                catch(Exception ex) { result.Text="上传失败："+Explain(ex);
                    Notice("音乐上传失败："+Explain(ex),true); }
                finally { busy=false; upload.Enabled=true;
                    play.Enabled=true; pause.Enabled=true; stop.Enabled=true;
                    UpdateButtons(); }
            };
            play.Click += async (s,e) => await control(1);
            pause.Click += async (s,e) => await control(paused?3:2);
            stop.Click += async (s,e) => await control(0);
            apply.Click += async (s,e) => await control(4);
    }
    void Import()
    {
        using(var d=new OpenFileDialog { Title="导入照片到「"+currentAlbum+"」",
            Filter="图片|*.jpg;*.jpeg;*.png;*.bmp",Multiselect=true })
        {
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            try { int n=store.Import(currentAlbum,d.FileNames);
                RefreshPhotos(); RefreshAlbumOverview();
                Notice("已导入 "+n+" 张照片。",false); }
            catch(Exception ex) { Notice("导入失败："+ex.Message,true); }
        }
    }
    void NewAlbum()
    {
        using(var d=new Form { Text="新建画集",ClientSize=new Size(390,145),
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false,BackColor=bg })
        {
            L(d,"画集名称",section,ink,24,13,300,38);
            var input=new TextBox { Left=25,Top=60,Width=330,Font=body }; d.Controls.Add(input);
            var ok=B(d,"创建画集",true,245,102,110,34);
            ok.DialogResult=DialogResult.OK; d.AcceptButton=ok;
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            try { currentAlbum=store.CreateAlbum(input.Text); RefreshAlbums();
                Page(PageMode.Album); }
            catch(Exception ex) { Notice(ex.Message,true); }
        }
    }
    void RenameAlbum(string album)
    {
        using(var d=new Form { Text="重命名画集",ClientSize=new Size(390,155),
            StartPosition=FormStartPosition.CenterParent,BackColor=bg,
            FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false }) {
            L(d,"新的画集名称",section,ink,24,15,340,40);
            var input=new TextBox { Left=25,Top=64,Width=330,Font=body,
                Text=album }; d.Controls.Add(input);
            var save=B(d,"保存名称",true,243,108,112,35);
            save.DialogResult=DialogResult.OK; d.AcceptButton=save;
            d.Shown += (s,e) => { input.SelectAll(); input.Focus(); };
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            try {
                string renamed=store.RenameAlbum(album,input.Text);
                if(currentAlbum==album) currentAlbum=renamed;
                ClearSelection(); RefreshAlbums(); Page(pageMode);
                Notice("画集已重命名为「"+renamed+"」。",false);
            } catch(Exception ex) { Notice("重命名失败："+ex.Message,true); }
        }
    }
    void ManageDialog()
    {
        string[] items=store.Photos(currentAlbum);
        using(var d=new Form { Text="管理画集",ClientSize=new Size(760,630),
            StartPosition=FormStartPosition.CenterParent,BackColor=bg,
            FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false }) {
            L(d,"管理「"+currentAlbum+"」",section,ink,25,17,490,44);
            var summary=L(d,"勾选要处理的照片",small,muted,27,59,475,27);
            var list=new FlowLayoutPanel { Left=25,Top=96,Width=710,Height=391,
                FlowDirection=FlowDirection.TopDown,WrapContents=false,
                AutoScroll=true,BackColor=paper,Padding=new Padding(7) };
            d.Controls.Add(list);
            var selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var checks=new List<CheckBox>();
            var target=new ComboBox { Left=260,Top=511,Width=200,
                DropDownStyle=ComboBoxStyle.DropDownList,Font=body,Visible=false };
            target.Items.AddRange(store.Albums().Where(x => x!=currentAlbum &&
                x!=GalleryStore.FavoriteAlbum)
                .Cast<object>().ToArray());
            if(target.Items.Count>0) target.SelectedIndex=0;
            d.Controls.Add(target);
            var move=B(d,"批量迁移",false,476,508,124,38);
            var confirmMove=B(d,"确认迁移",true,476,508,124,38);
            confirmMove.Visible=false;
            var delete=B(d,"批量删除",false,610,508,124,38);
            Action update=() => {
                summary.Text="已选择 "+selected.Count+" / "+items.Length+" 张照片";
                move.Enabled=selected.Count>0 && target.SelectedItem!=null &&
                    currentAlbum!=GalleryStore.FavoriteAlbum;
                delete.Enabled=selected.Count>0;
            };
            foreach(string path in items) {
                string item=path;
                var row=new Panel { Width=677,Height=78,BackColor=paper,
                    Margin=new Padding(0,0,0,5),Cursor=Cursors.Hand };
                var thumb=new PictureBox { Left=8,Top=7,Width=62,Height=62,
                    SizeMode=PictureBoxSizeMode.Zoom,
                    BackColor=Color.FromArgb(240,242,245) };
                try { thumb.Image=Thumbnail(path,62,62); } catch { }
                row.Controls.Add(thumb);
                var check=new CheckBox { Left=88,Top=21,Width=560,Height=36,
                    Text=Path.GetFileName(path),Font=body,BackColor=paper,
                    ForeColor=ink,AutoEllipsis=true };
                row.Controls.Add(check); checks.Add(check);
                check.CheckedChanged += (s,e) => {
                    if(check.Checked) selected.Add(item); else selected.Remove(item);
                    update();
                };
                row.Click += (s,e) => check.Checked=!check.Checked;
                thumb.Click += (s,e) => check.Checked=!check.Checked;
                list.Controls.Add(row);
            }
            var selectAll=B(d,"全选",false,532,22,90,38);
            selectAll.BringToFront();
            selectAll.Click += (s,e) =>
                { foreach(CheckBox check in checks) check.Checked=true; };
            var clearAll=B(d,"清空",false,632,22,90,38);
            clearAll.BringToFront();
            clearAll.Click += (s,e) =>
                { foreach(CheckBox check in checks) check.Checked=false; };
            var hint=L(d,"迁移会从当前画集移出照片，并保留收藏和显示编辑。",
                small,muted,26,564,710,28);
            update();
            move.Click += (s,e) => { target.Visible=true; move.Visible=false;
                confirmMove.Visible=true; target.Focus(); };
            confirmMove.Click += (s,e) => {
                string destination=target.SelectedItem as string;
                if(destination==null || selected.Count==0) return;
                try {
                    int moved=store.MovePhotos(currentAlbum,selected.ToArray(),destination);
                    ClearSelection(); RefreshAlbums();
                    d.Close(); Notice("已将 "+moved+" 张照片迁移到「"+destination+"」。",false);
                } catch(Exception ex) { RefreshAlbums();
                    hint.Text="迁移未完成，请检查两个画集："+ex.Message; }
            };
            delete.Click += (s,e) => {
                if(selected.Count==0 || MessageBox.Show(d,
                    "确定永久删除选中的 "+selected.Count+" 张照片？",
                    "批量删除",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning)!=DialogResult.Yes) return;
                try {
                    ClearSelection();
                    foreach(string path in selected) store.DeletePhoto(currentAlbum,path);
                    RefreshAlbums();
                    int removed=selected.Count;
                    d.Close(); Notice("已删除 "+removed+" 张照片。",false);
                } catch(Exception ex) { RefreshAlbums();
                    hint.Text="部分照片可能已删除，请检查画集："+ex.Message; }
            };
            d.FormClosed += (s,e) => {
                foreach(Control row in list.Controls)
                    foreach(PictureBox box in row.Controls.OfType<PictureBox>())
                        if(box.Image!=null) box.Image.Dispose();
            };
            d.ShowDialog(this);
        }
    }
    void ClearSelection()
    {
        currentPhoto=null; preview.Image=null;
        if(frame!=null) { frame.Dispose(); frame=null; }
        caption.Text="选择照片后生成六色预览";
        UpdateButtons();
    }
    async Task Select(string path)
    {
        if(busy) return;
        busy=true; UpdateButtons(); Notice("正在生成六色预览…",false);
        try
        {
            FrameEdit edit=FrameEdit.Load(path);
            FrameEncoder.ColorMode mode=colorMode.SelectedIndex==1 ?
                FrameEncoder.ColorMode.Atkinson : FrameEncoder.ColorMode.FloydSteinberg;
            FrameData next=await Task.Run(() => { using(Image image=Image.FromFile(path))
                return FrameEncoder.Encode(image,edit,mode); });
            preview.Image=null; if(frame!=null) frame.Dispose();
            frame=next; currentPhoto=path; preview.Image=frame.Preview;
            caption.Text=Path.GetFileNameWithoutExtension(path);
            Notice("预览已准备好。",false);
            RefreshPhotos();
        }
        catch(Exception ex) { Notice("图片处理失败："+ex.Message,true); }
        finally { busy=false; UpdateButtons(); }
    }
    void DeleteSelectedPhoto()
    {
        if(currentPhoto==null || MessageBox.Show(this,
            currentAlbum==GalleryStore.FavoriteAlbum?"从收藏中移除这张照片？":"确定删除这张照片？",
            "删除照片",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes) return;
        try { store.DeletePhoto(currentAlbum,currentPhoto); ClearSelection();
            RefreshPhotos(); RefreshAlbumOverview(); Notice("已删除。",false); }
        catch(Exception ex) { Notice("删除失败："+ex.Message,true); }
    }
    async Task Connect(bool manual)
    {
        if(busy || connecting) return;
        connecting=true; UpdateButtons();
        connection.Text="○  正在寻找相框";
        deviceStatus.Text="正在自动寻找相框…";
        try
        {
            string address=await Task.Run(() => {
                string found=FrameClient.Discover(ip.Text.Trim());
                if(found!=null) return found;
                string serial=WifiProvisioner.FindFramePort();
                if(serial==null) return null;
                framePort=serial;
                string local=WifiProvisioner.CurrentIp(serial);
                if(local==null) return null;
                FrameClient.GetStatus(local);
                return local;
            });
            if(address==null) throw new InvalidOperationException(
                "还没找到相框。请确认相框已通电；首次配网请连接 TTL 调试口后搜索 Wi-Fi。");
            ip.Text=address;
            FrameStatus s=await Task.Run(() => FrameClient.GetStatus(address));
            connected=true; SaveIp();
            displayedFrameRevision=0;
            requestedFrameRevision=0;
            statusTimer.Start();
            networkStatus.Text="已与相框处在同一 Wi-Fi 下。";
            syncingColorMode=true;
            colorMode.SelectedIndex=s.ColorMode==1?1:0;
            syncingColorMode=false;
            ShowDeviceStatus(s);
            if(manual) Notice("相框已连接。",false);
        }
        catch(Exception ex)
        {
            connected=false; connection.Text="○  相框未连接"; connection.ForeColor=muted;
            networkStatus.Text="局域网：未连接 · 请确认电脑与相框在同一网络";
            statusTimer.Stop();
            string message=ex is WebException?Explain(ex):WifiError(ex);
            deviceStatus.Text=message; deviceDetails.Text="等待相框连接";
            if(manual) Notice(message,true);
        }
        finally { connecting=false; UpdateButtons(); }
    }
    void ShowDeviceStatus(FrameStatus s)
    {
        if(latestFrameStatus!=null &&
           (s.Job<latestFrameStatus.Job || s.FrameRevision<latestFrameStatus.FrameRevision)) {
            displayedFrameRevision=0;
            requestedFrameRevision=0;
        }
        latestFrameStatus=s;
        if(s.FrameRevision>0 && s.FrameRevision!=displayedFrameRevision &&
           s.FrameRevision!=requestedFrameRevision && !fetchingFrame)
            LoadCurrentFrame(s.FrameRevision);
        homePause.Text=s.PlanEnabled?"暂停轮播":"继续轮播";
        string shown=null;
        if(currentFramePath!=null && s.PlanEnabled && s.CurrentSlot!=manualBaseSlot)
            currentFramePath=null;
        if(currentFramePath!=null) shown=currentFramePath;
        else if(s.PlanCount>0 && s.PlanCount==planPaths.Length &&
            s.CurrentSlot>=0 && s.CurrentSlot<planPaths.Length)
            shown=planPaths[s.CurrentSlot];
        if(displayedFrameRevision>0 && displayedFrameRevision==s.FrameRevision) {
            currentFrameHint.Text="相框回传的当前画面";
        } else if(shown!=null && File.Exists(shown)) {
            if(currentFrameImage.Tag as string != shown) {
                Image old=currentFrameImage.Image;
                currentFrameImage.Image=Thumbnail(shown,132,159);
                currentFrameImage.Tag=shown;
                if(old!=null) old.Dispose();
            }
            currentFrameHint.Text="根据本机记录显示："+Path.GetFileNameWithoutExtension(shown);
        } else {
            Image old=currentFrameImage.Image;
            currentFrameImage.Image=null; currentFrameImage.Tag=null;
            if(old!=null) old.Dispose();
            currentFrameHint.Text=s.FrameRevision==0?
                "相框已连接；刷新一张照片后即可预览当前画面。":
                "正在读取相框当前画面…";
        }
        connection.Text=s.Busy?"●  相框正在刷新":"●  已与相框处在同一WiFi下。";
        networkStatus.Text="已与相框处在同一 Wi-Fi 下。";
        connection.ForeColor=Color.FromArgb(88,119,78);
        deviceStatus.Text=s.Busy?(s.Phase==2?
            "正在刷新 · 已用 "+s.RefreshElapsedSeconds+" 秒（通常约 30 秒）":
            "已连接 · 正在处理画面"):"已连接 · 设备空闲";
        string problem=s.LastError==0?"":s.LastError==2?" · 最近一次保存失败":
            " · 最近一次刷新失败";
        string current=s.CurrentSlot<0?"等待首张":"当前第 "+(s.CurrentSlot+1)+" 张";
        if(s.PlanCount==planNames.Length && s.CurrentSlot>=0 &&
           s.CurrentSlot<planNames.Length)
            current+="（本机记录："+planNames[s.CurrentSlot]+"）";
        deviceDetails.Text=s.PlanEnabled?
            "轮播中 · "+s.PlanCount+" 张 · "+current+" · 间隔 "+
                (s.IntervalSeconds/60)+" 分钟"+problem:
            "轮播未开启"+problem;
        if(s.PlanEnabled && !s.ClockReady)
            deviceDetails.Text+=" · 等待网络校时";
        if(pomoClock!=null) {
            if(!pomoLoaded) {
                pomoFocus.Value=Math.Max(1,Math.Min(180,s.PomoFocus));
                pomoRest.Value=Math.Max(1,Math.Min(60,s.PomoRest));
                pomoCycles.Value=Math.Max(0,Math.Min(12,s.PomoCycles));
                pomoVolume.Value=Math.Max(0,Math.Min(100,s.PomoVolume));
                pomoLoaded=true;
            }
            pomoRunning=s.PomoRunning; pomoPaused=s.PomoPaused;
            pomoRemaining=s.PomoRunning?s.PomoRemaining:(int)pomoFocus.Value*60;
            pomoStage.Text=!s.PomoRunning?"准备开始":
                s.PomoPaused?"已暂停 · "+(s.PomoResting?"休息":"专注"):
                s.PomoResting?"休息时间 · 起身走走":"专注时间";
            pomoProgress.Text="完成 "+s.PomoDone+" / "+
                (s.PomoCycles==0?"不限":s.PomoCycles.ToString())+" 轮";
            pomoPause.Text=s.PomoPaused?"继续":"暂停";
            pomoPause.Enabled=s.PomoRunning;
            RenderPomodoroClock();
        }
        UpdateButtons();
    }
    async void LoadCurrentFrame(int revision)
    {
        fetchingFrame=true;
        requestedFrameRevision=revision;
        try {
            string address=ip.Text.Trim();
            byte[] payload=await Task.Run(() => FrameClient.GetCurrentFrame(address));
            Bitmap picture=await Task.Run(() => FrameEncoder.DecodePreview(payload));
            if(IsDisposed || !connected || latestFrameStatus==null ||
               latestFrameStatus.FrameRevision!=revision) { picture.Dispose(); return; }
            Image old=currentFrameImage.Image;
            currentFrameImage.Image=picture;
            currentFrameImage.Tag=null;
            displayedFrameRevision=revision;
            currentFrameHint.Text="相框回传的当前画面";
            if(old!=null) old.Dispose();
        } catch(Exception ex) {
            if(!IsDisposed && latestFrameStatus!=null &&
               latestFrameStatus.FrameRevision==revision)
                currentFrameHint.Text="画面读取失败："+Explain(ex);
        } finally { fetchingFrame=false; }
    }
    async Task HomeNext()
    {
        if(!connected) return;
        try { await Task.Run(() => FrameClient.Next(ip.Text.Trim()));
            currentFramePath=null;
            currentFrameHint.Text="已请求切换，刷新约需 30 秒。"; }
        catch(Exception ex) { Notice("切换失败："+Explain(ex),true); }
    }
    async Task HomePause()
    {
        if(!connected || planPaths.Length==0) return;
        if(latestFrameStatus==null || latestFrameStatus.PlanCount!=planPaths.Length) {
            Notice("相框上的播放计划与本机记录不同，请先重新应用播放计划。",true);
            return;
        }
        try {
            bool enabled=homePause.Text=="继续轮播";
            await Task.Run(() => FrameClient.SavePlan(ip.Text.Trim(),planPaths.Length,
                planInterval,planShuffle,planStart,planEnd,enabled));
            homePause.Text=enabled?"暂停轮播":"继续轮播";
            currentFrameHint.Text=enabled?"轮播已继续。":"轮播已暂停，画面保留。";
        } catch(Exception ex) { Notice("轮播操作失败："+Explain(ex),true); }
    }
    async Task HomeClear()
    {
        if(!connected || MessageBox.Show(this,"将停止轮播并把屏幕刷新为白色，继续吗？",
            "清除屏幕",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) return;
        try {
            string address=ip.Text.Trim();
            FrameEncoder.ColorMode mode=colorMode.SelectedIndex==1?
                FrameEncoder.ColorMode.Atkinson:FrameEncoder.ColorMode.FloydSteinberg;
            await Task.Run(() => {
                FrameClient.SavePlan(address,0,60,false,0,0,false);
                using(var blank=new Bitmap(1200,1600)) {
                    using(Graphics g=Graphics.FromImage(blank)) g.Clear(Color.White);
                    using(FrameData data=FrameEncoder.Encode(blank,new FrameEdit(),mode))
                        FrameClient.Upload(address,data.Payload);
                }
            });
            currentFramePath=null;
            Image old=currentFrameImage.Image; currentFrameImage.Image=null;
            currentFrameImage.Tag=null; if(old!=null) old.Dispose();
            currentFrameHint.Text="正在把相框刷新为白色，约需 30 秒。";
            homePause.Text="继续轮播";
        } catch(Exception ex) { Notice("清除屏幕失败："+Explain(ex),true); }
    }
    static string AudioError(int code)
    {
        return code==1?"找不到音乐文件":code==2?"存储或内存不足":
            code==3?"音频硬件未就绪":code==4?"音频解码失败":
            code==5?"仅支持 16 位 MP3/WAV 音频":"未知错误";
    }
    async Task PollStatus()
    {
        if(busy || connecting || polling) return;
        if(!connected) return;
        polling=true;
        try { FrameStatus s=await Task.Run(() => FrameClient.GetStatus(ip.Text.Trim()));
            ShowDeviceStatus(s); }
        catch(Exception ex) { connected=false; statusTimer.Stop(); connection.Text="○  相框未连接";
            networkStatus.Text="局域网：未连接 · 请确认电脑与相框在同一网络";
            connection.ForeColor=muted; deviceStatus.Text=Explain(ex); UpdateButtons(); }
        finally { polling=false; }
    }
    async Task Send()
    {
        if(busy || frame==null || !connected) return;
        busy=true; UpdateButtons();
        try
        {
            Notice("正在发送照片…",false);
            int job=await Task.Run(() => FrameClient.Upload(ip.Text.Trim(),frame.Payload));
            Notice("相框已收到照片，正在刷新…",false);
            DateTime deadline=DateTime.UtcNow.AddMinutes(3);
            while(DateTime.UtcNow<deadline)
            {
                await Task.Delay(2000);
                FrameStatus s=await Task.Run(() => FrameClient.GetStatus(ip.Text.Trim()));
                if(s.Job!=job) throw new Exception("相框开始了其他刷新任务。");
                if(!s.Busy)
                {
                    if(!s.LastOk) throw new Exception("相框刷新失败，请检查屏幕接线和电源。");
                    currentFramePath=currentPhoto;
                    manualBaseSlot=s.CurrentSlot;
                    ShowDeviceStatus(s);
                    Notice("照片已显示在相框上。",false); return;
                }
            }
            throw new TimeoutException("等待屏幕刷新超时。");
        }
        catch(Exception ex) { Notice(Explain(ex),true); }
        finally { busy=false; UpdateButtons(); }
    }
    async Task ScanNetworks()
    {
        if(busy) return;
        busy=true; network.Items.Clear(); network.Enabled=false;
        password.Clear(); UpdateButtons(); Notice("正在让相框搜索附近的 Wi-Fi…",false);
        try
        {
            var result=await Task.Run(() => {
                if(connected) return new { Serial=(string)null,
                    Networks=FrameClient.ScanWifi(ip.Text.Trim()) };
                string serial=WifiProvisioner.FindFramePort();
                if(serial==null) throw new InvalidOperationException(
                    "未找到相框。请用 USB 数据线连接开发板的 TTL 调试口，等它启动后重试。");
                return new { Serial=serial, Networks=WifiProvisioner.Scan(serial) };
            });
            framePort=result.Serial;
            WifiNetwork[] found=result.Networks;
            network.Items.AddRange(found);
            network.Enabled=found.Length>0;
            if(found.Length>0) network.SelectedIndex=0;
            Notice(found.Length==0?"相框附近没有找到可选网络。":"找到 "+found.Length+" 个网络，请选择后输入密码。",found.Length==0);
        }
        catch(Exception ex) { Notice("搜索失败："+WifiError(ex),true); }
        finally { busy=false; UpdateButtons(); }
    }
    async Task ConfigureWifi()
    {
        var chosen=network.SelectedItem as WifiNetwork;
        if(busy || chosen==null) return;
        busy=true; UpdateButtons(); Notice("正在通过 USB 配置 Wi-Fi…",false);
        try
        {
            string com=framePort,name=chosen.Name,secret=chosen.RequiresPassword?password.Text:"";
            if(connected) {
                await Task.Run(() => FrameClient.ConnectWifi(ip.Text.Trim(),name,secret));
                password.Clear(); connected=false; statusTimer.Stop();
                connection.Text="○  相框正在切换 Wi-Fi";
                networkStatus.Text="已保存新网络；正在重新查找相框…";
                await Task.Delay(2500);
                busy=false;
                await Connect(false);
                Notice(connected?"相框已连接 "+name+"。":
                    "相框已保存 "+name+"；请让电脑连接同一 Wi-Fi 后点击重新查找。",false);
                return;
            }
            if(String.IsNullOrEmpty(com)) com=await Task.Run(() => WifiProvisioner.FindFramePort());
            if(String.IsNullOrEmpty(com)) throw new InvalidOperationException("未找到相框，请重新搜索 Wi-Fi。");
            string address=await Task.Run(() => WifiProvisioner.Configure(com,name,secret));
            password.Clear();
            if(address!="") {
                ip.Text=address; SaveIp();
                FrameStatus state=await Task.Run(() => FrameClient.GetStatus(address));
                connected=true; displayedFrameRevision=0; requestedFrameRevision=0;
                statusTimer.Start(); ShowDeviceStatus(state); UpdateButtons();
            }
            Notice("相框已连接 "+name+"。",false);
        }
        catch(Exception ex) { Notice("连接失败："+WifiError(ex),true); }
        finally { busy=false; UpdateButtons(); }
    }
    void UpdateButtons()
    {
        send.Enabled=!busy && connected && frame!=null;
        import.Enabled=!busy; connect.Enabled=!busy && !connecting;
        editButton.Enabled=!busy && currentPhoto!=null;
        deleteOne.Enabled=!busy && currentPhoto!=null;
        overviewPlan.Enabled=!busy;
        homeNext.Enabled=!busy && connected;
        homePause.Enabled=!busy && connected && planPaths.Length>0 &&
            latestFrameStatus!=null && latestFrameStatus.PlanCount==planPaths.Length;
        homeClear.Enabled=!busy && connected;
        musicNav.Enabled=!busy;
        manageButton.Enabled=!busy;
        scan.Enabled=!busy;
        configure.Enabled=!busy && network.SelectedItem is WifiNetwork;
    }
    void Notice(string message,bool error)
    {
        status.Text=message; status.ForeColor=error?Color.FromArgb(171,65,58):muted;
    }
    static string Explain(Exception ex)
    {
        var network=ex as WebException;
        if(network==null) return ex.Message;
        var response=network.Response as HttpWebResponse;
        if(response!=null) {
            if(response.StatusCode==HttpStatusCode.NotFound)
                return "相框固件尚未支持此功能，请先刷入新版固件。";
            if(response.StatusCode==HttpStatusCode.Conflict)
                return "相框正在处理另一张画面，请稍后重试。";
            if(response.StatusCode==HttpStatusCode.InternalServerError)
                return "相框保存或刷新失败，请检查存储剩余空间和设备状态。";
        }
        return "无法访问相框。请确认相框已通电，且电脑与相框在同一网络。";
    }
    static string WifiError(Exception ex)
    {
        if(ex is UnauthorizedAccessException || ex is IOException)
            return "连接线暂时被其他程序占用，请关闭后重试。";
        if(ex is TimeoutException) return "相框暂时没有回应，请稍后重试。";
        if(ex.Message.Contains("WIFI ERROR")) return "相框暂时无法连接该网络，请检查密码和信号。";
        return ex.Message;
    }
    static string LoadIp()
    {
        try { if(File.Exists(settings)) return File.ReadAllText(settings).Trim(); }
        catch(IOException) { }
        return "192.168.1.45";
    }
    void SaveIp()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(settings));
            File.WriteAllText(settings,ip.Text.Trim()); }
        catch(IOException) { }
    }
}

public sealed class CardPanel : Panel
{
    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }
    private static GraphicsPath Rounded(Rectangle rect,int radius)
    {
        var path=new GraphicsPath();
        int d=radius*2;
        path.AddArc(rect.Left,rect.Top,d,d,180,90);
        path.AddArc(rect.Right-d,rect.Top,d,d,270,90);
        path.AddArc(rect.Right-d,rect.Bottom-d,d,d,0,90);
        path.AddArc(rect.Left,rect.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if(Width<20 || Height<20) return;
        using(var path=Rounded(new Rectangle(0,0,Width,Height),12))
        {
            Region old=Region;
            Region=new Region(path);
            if(old!=null) old.Dispose();
        }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(Width<20 || Height<20) return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Rounded(new Rectangle(1,1,Width-3,Height-3),11))
        using(var pen=new Pen(Color.FromArgb(225,229,235)))
            e.Graphics.DrawPath(pen,path);
    }
}

public sealed class SoftButton : Button
{
    public bool Primary { get; set; }
    public bool Destructive { get; set; }
    public bool Selected { get; set; }
    public bool DragHighlighted { get; set; }
    private bool hover;
    public SoftButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle=FlatStyle.Flat;
    }
    protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover=false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Color background=Parent==null?Color.White:Parent.BackColor;
        e.Graphics.Clear(background);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        var rect=new Rectangle(1,1,Width-3,Height-3);
        using(var path=new GraphicsPath())
        {
            int r=9, d=r*2;
            path.AddArc(rect.Left,rect.Top,d,d,180,90);
            path.AddArc(rect.Right-d,rect.Top,d,d,270,90);
            path.AddArc(rect.Right-d,rect.Bottom-d,d,d,0,90);
            path.AddArc(rect.Left,rect.Bottom-d,d,d,90,90);
            path.CloseFigure();
            Color fill=!Enabled?Color.FromArgb(246,247,249):
                Selected?Color.FromArgb(255,239,228):
                Destructive?(hover?Color.FromArgb(172,42,44):Color.FromArgb(202,57,59)):
                Primary?(hover?Color.FromArgb(232,91,0):Color.FromArgb(255,105,18)):
                (hover?Color.FromArgb(246,247,249):Color.White);
            using(var brush=new SolidBrush(fill)) e.Graphics.FillPath(brush,path);
            if(!Primary && !Selected && !Destructive)
                using(var pen=new Pen(Color.FromArgb(225,229,235))) e.Graphics.DrawPath(pen,path);
            if(Focused && ShowFocusCues) using(var pen=new Pen(Color.FromArgb(119,130,148))) {
                pen.DashStyle=DashStyle.Dot;
                e.Graphics.DrawPath(pen,path);
            }
            if(DragHighlighted) using(var pen=new Pen(Color.FromArgb(255,105,18),2)) {
                pen.DashStyle=DashStyle.Dash;
                e.Graphics.DrawPath(pen,path);
            }
        }
        Color foreground=!Enabled?Color.FromArgb(151,159,172):
            Selected?Color.FromArgb(242,93,0):
            (Primary || Destructive)?Color.White:Color.FromArgb(31,40,55);
        bool left=TextAlign==ContentAlignment.MiddleLeft;
        Rectangle textRect=left?new Rectangle(rect.Left+16,rect.Top,rect.Width-22,rect.Height):rect;
        TextRenderer.DrawText(e.Graphics,Text,Font,textRect,foreground,
            (left?TextFormatFlags.Left:TextFormatFlags.HorizontalCenter) |
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
    }
}
