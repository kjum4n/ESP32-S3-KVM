using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Net.Sockets;
using System.Threading;
using AForge.Video.DirectShow;

class Kvm : Form {
    delegate IntPtr Hook(int code,IntPtr msg,IntPtr data);
    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id,Hook proc,IntPtr module,int thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr msg,IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    Hook kh,mh;
    IntPtr keyboard,mouse;
    static ComboBox ListBoxFor(int width){return new ComboBox{Width=width,DropDownStyle=ComboBoxStyle.DropDownList};}
    ComboBox sources=ListBoxFor(220),modes=ListBoxFor(175);
    PictureBox screen=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.Black};
    FlowLayoutPanel bar=new FlowLayoutPanel{Dock=DockStyle.Top,Padding=new Padding(7),AutoSize=true};
    Label status=new Label{Dock=DockStyle.Bottom,Height=36,TextAlign=ContentAlignment.MiddleCenter,ForeColor=Color.White};
    FilterInfoCollection devices;
    VideoCaptureDevice camera;
    VideoCapabilities[] formats;
    Bitmap pending;
    Button video;
    bool active,full,connecting;
    FormWindowState previous;
    int generation;
    TcpClient client;
    BlockingCollection<byte[]> queue;
    Point anchor,original;
    byte mod,buttons;
    List<byte> keys=new List<byte>();
    int dx,dy,wheel,pan,ticks;
    Button Add(string text,Action click){
        Button b=new Button{Text=text,AutoSize=true,FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(42,61,85),ForeColor=Color.White,Padding=new Padding(4,0,4,0)};
        b.FlatAppearance.BorderSize=0;
        b.Click+=delegate{click();};
        bar.Controls.Add(b);return b;
    }
    void State(string s){
        status.BackColor=active?Color.Teal:Color.FromArgb(33,49,70);
        status.Text=s;
    }
    TcpClient dvd;
    Button mount;
    Label disc=new Label{AutoSize=true,ForeColor=Color.LightSkyBlue,Margin=new Padding(6,7,2,0)};
    long transferred;
    string filename;
    void Eject(string message){
        var c=dvd;dvd=null;if(c!=null)c.Close();
        mount.Text="Выбрать ISO";disc.Text=message;
    }
    static void ReadFully(System.IO.Stream s,byte[] b,int pos,int count){
        while(count>0){
            int n=s.Read(b,pos,count);if(n<=0)throw new System.IO.EndOfStreamException("Потеряна связь с приводом");
            pos+=n;count-=n;
        }
    }
    static int Sector(System.IO.Stream f,byte[] request,byte[] output){
        uint lba=BitConverter.ToUInt32(request,0);
        uint n=BitConverter.ToUInt32(request,4);
        if(n>4096||n%2048!=0||2048L*lba+n>f.Length)throw new Exception("Некорректный запрос сектора");
        output[0]=75;
        if(n>0){f.Position=2048L*lba;ReadFully(f,output,1,(int)n);}
        return (int)n;
    }
    void ToggleDisc(){
        if(dvd!=null){Eject("Диск извлечён");return;}
        using(var dialog=new OpenFileDialog{Title="Подключить DVD только для чтения",Filter="Образ диска (*.iso)|*.iso"}){
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            string path=dialog.FileName;
            filename=System.IO.Path.GetFileName(path);
            if(filename.Length>42)filename=filename.Substring(0,35)+"….iso";
            var c=dvd=new TcpClient{NoDelay=true,ReceiveTimeout=4000,SendTimeout=1500};
            Interlocked.Exchange(ref transferred,0);
            mount.Text="Извлечь ISO";disc.Text="Подключение…";
            ThreadPool.QueueUserWorkItem(delegate{
                try{
                    using(var f=System.IO.File.Open(path,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read)){
                        if(f.Length<17*2048||f.Length%2048!=0||f.Length/2048>uint.MaxValue)throw new Exception("Проверьте размер ISO. Требуются сектора 2048 байт.");
                        var ar=c.BeginConnect("192.168.4.1",47833,null,null);
                        if(!ar.AsyncWaitHandle.WaitOne(2500))throw new Exception("Нет связи с приводом S3-KVM");
                        c.EndConnect(ar);
                        var stream=c.GetStream();
                        byte[] req=new byte[8],resp=new byte[4097];
                        ReadFully(stream,req,0,5);
                        if(System.Text.Encoding.ASCII.GetString(req,0,5)!="S3DVD")throw new Exception("Неизвестный привод");
                        stream.Write(BitConverter.GetBytes((uint)(f.Length/2048)),0,4);
                        Ui(delegate{if(dvd==c)disc.Text=filename+"  •  только чтение";});
                        while(true){
                            ReadFully(stream,req,0,8);
                            int n=Sector(f,req,resp);
                            stream.Write(resp,0,n+1);
                            Interlocked.Add(ref transferred,n);
                        }
                    }
                }catch(Exception e){Ui(delegate{if(dvd==c)Eject("ISO отключён • "+e.Message);});}
                finally{c.Close();}
            });
        }
    }

    Kvm(){
        Text="S3 KVM   /   Консоль сервера";
        Font=new Font("Segoe UI",10);
        BackColor=Color.FromArgb(20,30,45);
        ClientSize=new Size(1160,710); MinimumSize=new Size(720,420);
        Controls.Add(screen);Controls.Add(bar);Controls.Add(status);
        status.UseMnemonic=false;
        status.Padding=new Padding(10,6,10,6);
        Action fit=delegate{
            int width=Math.Max(1,ClientSize.Width-status.Padding.Horizontal-8);
            int h=TextRenderer.MeasureText(status.Text,status.Font,new Size(width,int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.TextBoxControl).Height;
            status.Height=Math.Max(36,Math.Max(status.Font.Height,h)+status.Padding.Vertical+8);
            disc.MaximumSize=new Size(Math.Max(100,ClientSize.Width-44),0);
        };
        status.TextChanged+=delegate{fit();};
        status.FontChanged+=delegate{fit();};
        ClientSizeChanged+=delegate{fit();};
        fit();
        bar.Controls.Add(sources);bar.Controls.Add(modes);
        Add("Обновить",RefreshSources);
        video=Add("Видео",Video);
        Add("Во весь экран",Fullscreen);
        Add("Управлять",delegate{Connect(false);});
        Add("Ctrl + Alt + Del",delegate{Connect(true);});
        mount=Add("Выбрать ISO",ToggleDisc);
        bar.Controls.Add(disc);
        var meter=new System.Windows.Forms.Timer{Interval=500};
        meter.Tick+=delegate{
            long n=Interlocked.Read(ref transferred);
            if(dvd!=null&&n>0)disc.Text=filename+"   •   передано "+(n/1048576.0).ToString("F2")+" МБ";
        };
        meter.Start();
        screen.DoubleClick+=delegate{if(!active)Fullscreen();};
        sources.SelectedIndexChanged+=delegate{LoadModes();};
        kh=Keyboard;mh=MouseInput;
        Deactivate+=delegate{if(active||connecting)Stop("Управление возвращено ноутбуку");};
        FormClosing+=delegate{Stop("");Eject("");StopVideo();};
        KeyPreview=true;
        KeyDown+=delegate(object o,KeyEventArgs e){
            if(!active&&full&&(e.KeyCode==Keys.Escape||e.KeyCode==Keys.F11)){e.SuppressKeyPress=true;Fullscreen();}
            else if(!active&&e.KeyCode==Keys.F11){e.SuppressKeyPress=true;Fullscreen();}
            else if(!active&&e.KeyCode==Keys.F8&&e.Modifiers==Keys.None){e.SuppressKeyPress=true;Connect(false);}
        };
        var timer=new System.Windows.Forms.Timer{Interval=15};
        timer.Tick+=delegate{
            Bitmap b=Interlocked.Exchange(ref pending,null);
            if(b!=null){var old=screen.Image;screen.Image=b;if(old!=null)old.Dispose();}
            if(active){
                if(GetForegroundWindow()!=Handle){Stop("Окно потеряло фокус");return;}
                if(dx!=0||dy!=0||Math.Abs(wheel)>=120||Math.Abs(pan)>=120||++ticks>=6)Push();
            }
        };
        timer.Start();
        Shown+=delegate{RefreshSources();};
    }
    void Fullscreen(){
        if(active)return;
        if(!full){previous=WindowState;WindowState=FormWindowState.Normal;FormBorderStyle=FormBorderStyle.None;WindowState=FormWindowState.Maximized;}
        else{WindowState=FormWindowState.Normal;FormBorderStyle=FormBorderStyle.Sizable;WindowState=previous;}
        full=!full;bar.Visible=!full;
    }
    void RefreshSources(){
        StopVideo();sources.Items.Clear();modes.Items.Clear();
        State("Подключите карту захвата и нажмите «Обновить»");
        try{
            devices=new FilterInfoCollection(FilterCategory.VideoInputDevice);
            foreach(FilterInfo f in devices)sources.Items.Add(f.Name);
            for(int i=0;i<sources.Items.Count;i++){
                string n=sources.Items[i].ToString().ToLowerInvariant();
                if(n.Contains("capture")||n.Contains("ms2130")||n.Contains("usb video")||n.Contains("hdmi")){sources.SelectedIndex=i;break;}
            }
            if(sources.Items.Count>0 && sources.SelectedIndex<0)State("Выберите карту в списке слева и нажмите «Видео»");
        }catch(Exception e){State(e.Message);}
    }
    void LoadModes(){
        modes.Items.Clear();formats=null;
        if(sources.SelectedIndex<0)return;
        try{
            var d=new VideoCaptureDevice(devices[sources.SelectedIndex].MonikerString);
            formats=d.VideoCapabilities;
            int best=0;
            foreach(var f in formats){
                int i=modes.Items.Add(f.FrameSize.Width+" × "+f.FrameSize.Height+"  /  "+f.AverageFrameRate+" fps");
                if(f.FrameSize.Width==1920&&f.FrameSize.Height==1080&&(formats[best].FrameSize!=f.FrameSize||f.AverageFrameRate>formats[best].AverageFrameRate))best=i;
            }
            if(modes.Items.Count>0)modes.SelectedIndex=best;
            State("Выберите карту и нажмите «Видео»     •     F8  Управление     •     F11  Во весь экран");
        }catch(Exception e){State(e.Message);}
    }
    void StopVideo(){
        var d=camera;camera=null;
        if(d!=null)d.SignalToStop();
        var b=Interlocked.Exchange(ref pending,null);if(b!=null)b.Dispose();
        var old=screen.Image;screen.Image=null;if(old!=null)old.Dispose();
        video.Text="Видео";sources.Enabled=modes.Enabled=true;
    }
    void Video(){
        if(camera!=null){StopVideo();State("Видео выключено");return;}
        if(sources.SelectedIndex<0)return;
        try{
            var d=new VideoCaptureDevice(devices[sources.SelectedIndex].MonikerString);
            camera=d;
            if(modes.SelectedIndex>=0)d.VideoResolution=formats[modes.SelectedIndex];
            d.NewFrame+=delegate(object o,AForge.Video.NewFrameEventArgs e){
                if(camera!=d)return;
                var old=Interlocked.Exchange(ref pending,(Bitmap)e.Frame.Clone());if(old!=null)old.Dispose();
            };
            d.VideoSourceError+=delegate(object o,AForge.Video.VideoSourceErrorEventArgs e){
                Ui(delegate{if(camera==d){Stop("Ошибка видео • "+e.Description);StopVideo();}});
            };
            d.PlayingFinished+=delegate{Ui(delegate{if(camera==d){Stop("Видеосигнал потерян");StopVideo();}});};
            d.Start();video.Text="Стоп видео";sources.Enabled=modes.Enabled=false;
            State("F8  Управление     •     F11  Во весь экран     •     Для управления подключитесь к S3-KVM");
        }catch(Exception e){StopVideo();State(e.Message);}
    }
    void Ui(Action a){try{BeginInvoke(a);}catch(InvalidOperationException){}}
    void Connect(bool cad){
        if(active||connecting)return;
        int id=++generation;
        connecting=true;
        State("Подключение к S3-KVM…");
        var c=client=new TcpClient{NoDelay=true,ReceiveTimeout=750,SendTimeout=500};
        var q=queue=new BlockingCollection<byte[]>(32);
        ThreadPool.QueueUserWorkItem(delegate{
            try{
                var ar=c.BeginConnect("192.168.4.1",47832,null,null);
                if(!ar.AsyncWaitHandle.WaitOne(2200))throw new Exception("Нет ответа от S3-KVM. Проверьте Wi-Fi.");
                c.EndConnect(ar);
                NetworkStream stream=c.GetStream();
                byte[] hello=new byte[5];
                for(int i=0;i<5;i++){int n=stream.ReadByte();if(n<0)throw new Exception("Нет ответа");hello[i]=(byte)n;}
                string name=System.Text.Encoding.ASCII.GetString(hello);
                if(name=="NOUSB")throw new Exception("Сервер не определил USB HID. Проверьте порт OTG.");
                if(name!="S3KV1")throw new Exception("Неверный ответ устройства");
                Ui(delegate{
                    if(id!=generation)return;
                    if(GetForegroundWindow()!=Handle){Stop("Окно неактивно");return;}
                    if(cad){
                        byte[] p=new byte[13];p[0]=83;p[1]=5;p[2]=76;q.Add(p);
                    }else StartControl();
                });
                byte[] frame;
                while(q.TryTake(out frame,450)){
                    stream.Write(frame,0,13);
                    if(stream.ReadByte()!=75)throw new Exception("Потеряна связь с платой");
                    if(cad){
                        Thread.Sleep(100);
                        frame[1]=frame[2]=0;stream.Write(frame,0,13);
                        if(stream.ReadByte()!=75)throw new Exception("Нет подтверждения");
                        Ui(delegate{if(id==generation)Stop("Ctrl + Alt + Del отправлено");});return;
                    }
                }
                throw new Exception("Передача остановлена");
            }catch(Exception e){Ui(delegate{if(id==generation)Stop(e.Message);});}
            finally{c.Close();}
        });
    }
    void StartControl(){
        connecting=false;
        original=Cursor.Position;
        anchor=screen.PointToScreen(new Point(screen.Width/2,screen.Height/2));
        endAsDelete=false;keys.Clear();mod=buttons=0;dx=dy=wheel=pan=ticks=0;
        keyboard=SetWindowsHookEx(13,kh,GetModuleHandle(null),0);
        mouse=SetWindowsHookEx(14,mh,GetModuleHandle(null),0);
        if(keyboard==IntPtr.Zero||mouse==IntPtr.Zero){Stop("Не удалось включить управление");return;}
        Cursor.Position=anchor;active=true;Cursor.Hide();Push();
        State("●   СЕРВЕР     •     Ctrl + Alt + F8  вернуть управление ноутбуку     •     Ctrl + Alt + End  отправить Ctrl + Alt + Del");
    }
    void Stop(string reason){
        generation++;connecting=false;
        if(active){Cursor.Show();active=false;Cursor.Position=original;}
        active=false;
        if(keyboard!=IntPtr.Zero)UnhookWindowsHookEx(keyboard);
        if(mouse!=IntPtr.Zero)UnhookWindowsHookEx(mouse);
        keyboard=mouse=IntPtr.Zero;
        if(client!=null)client.Close();client=null;
        State(reason+"     •     F8  Управление     •     F11  Во весь экран");
    }
    static int Clip(int x){return Math.Max(-127,Math.Min(127,x));}
    void Push(){
        int x=Clip(dx),y=Clip(dy),w=Clip(wheel/120),h=Clip(pan/120);
        dx-=x;dy-=y;wheel-=120*w;pan-=120*h;ticks=0;
        byte[] p=new byte[13];p[0]=83;p[1]=mod;keys.CopyTo(p,2);p[8]=buttons;
        p[9]=(byte)x;p[10]=(byte)y;p[11]=(byte)w;p[12]=(byte)h;
        if(!queue.TryAdd(p))Stop("Связь слишком медленная");
    }
    // Set 1 scan codes to USB HID usages, independent of the laptop layout.
    static readonly byte[] scan={
        0,41,30,31,32,33,34,35,36,37,38,39,45,46,42,43,
        20,26,8,21,23,28,24,12,18,19,47,48,40,224,4,22,
        7,9,10,11,13,14,15,51,52,53,225,49,29,27,6,25,
        5,17,16,54,55,56,229,85,226,44,57,58,59,60,61,62,
        63,64,65,66,67,83,71,95,96,97,86,92,93,94,87,89,
        90,91,98,99,0,0,100,68,69};
    static byte Usage(int vk,int sc,bool ext){
        if(vk==19)return 72;
        if(vk==44)return 70;
        if(vk>=124&&vk<=135)return (byte)(104+vk-124);
        if(ext)switch(sc){
            case 28:return 88;case 29:return 228;case 53:return 84;case 56:return 230;
            case 71:return 74;case 72:return 82;case 73:return 75;case 75:return 80;case 77:return 79;
            case 79:return 77;case 80:return 81;case 81:return 78;case 82:return 73;case 83:return 76;
            case 91:return 227;case 92:return 231;case 93:return 101;case 69:return 83;default:return 0;
        }
        return sc>=0&&sc<scan.Length?scan[sc]:(byte)0;
    }
    bool endAsDelete;
    IntPtr Keyboard(int code,IntPtr msg,IntPtr data){
        if(code<0||!active||GetForegroundWindow()!=Handle)return CallNextHookEx(keyboard,code,msg,data);
        int flags=Marshal.ReadInt32(data,8);
        byte u=Usage(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4),(flags&1)!=0);
        bool down=(flags&128)==0,combo=(mod&17)!=0&&(mod&68)!=0;
        if(combo&&u==65&&down){Stop("Управление на ноутбуке");return (IntPtr)1;}
        if(u==77&&(endAsDelete||combo)){endAsDelete=down;u=76;}
        if(u>=224){int mask=1<<(u-224);mod=(byte)(down?mod|mask:mod&~mask);}
        else if(u!=0){
            if(down){if(keys.Count<6&&!keys.Contains(u))keys.Add(u);}
            else keys.Remove(u);
        }
        Push();return (IntPtr)1;
    }
    IntPtr MouseInput(int code,IntPtr msg,IntPtr data){
        if(code<0||!active||GetForegroundWindow()!=Handle)return CallNextHookEx(mouse,code,msg,data);
        int m=msg.ToInt32(),value=Marshal.ReadInt32(data,8)>>16;
        if(m==512){
            dx+=Marshal.ReadInt32(data)-anchor.X;dy+=Marshal.ReadInt32(data,4)-anchor.Y;
        }else{
            int bit=m==513||m==514?1:m==516||m==517?2:m==519||m==520?4:m==523||m==524?(value==1?8:16):0;
            if(m==522)wheel+=value;
            if(m==526)pan+=value;
            buttons=(byte)((m==513||m==516||m==519||m==523)?buttons|bit:buttons&~bit);
            Push();
        }
        return (IntPtr)1;
    }
    [STAThread] static void Main(){
        SetProcessDPIAware();Application.EnableVisualStyles();Application.Run(new Kvm());
    }
}





