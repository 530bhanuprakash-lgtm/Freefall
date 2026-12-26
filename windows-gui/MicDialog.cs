using System;
using System.IO;
using System.Media;
using System.Windows.Forms;
using System.Diagnostics;

namespace FreefallGui
{
    internal sealed class MicDialog : Form
    {
        readonly Timer timer=new Timer{Interval=80};
        readonly Stopwatch clock=new Stopwatch();
        readonly ComboBox inputs=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=410};
        readonly ProgressBar meter=new ProgressBar{Width=410};
        readonly Label info=new Label{Width=410,Height=50,Text="Say a short sentence, then play it back to check clarity."};
        readonly Button record=new Button{Text="Record 6s",AutoSize=true};
        readonly Button play=new Button{Text="Play",Enabled=false,AutoSize=true};
        readonly Button test=new Button{Text="Test Parakeet",AutoSize=true,Enabled=false};
        byte[] sample;
        readonly Button save=new Button{Text="Use input",AutoSize=true};
        MicCapture mic;
        SoundPlayer player;
        public MicDialog(LocalVoiceWorker worker)
        {
            Text="Microphone | Parakeet and Gemini";
            StartPosition=FormStartPosition.CenterScreen;
            AutoScaleMode=AutoScaleMode.Dpi;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;
            AutoSize=true;
            AutoSizeMode=AutoSizeMode.GrowAndShrink;
            var layout=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,Padding=new Padding(14),WrapContents=false};
            var row=new FlowLayoutPanel{AutoSize=true};
            row.Controls.AddRange(new Control[]{record,play,save,test});
            layout.Controls.AddRange(new Control[]{inputs,meter,info,row});
            Controls.Add(layout);
            foreach(string name in MicCapture.Devices().Keys) inputs.Items.Add(name);
            inputs.SelectedItem=SettingsStore.MicInput;
            if(inputs.SelectedIndex<0) inputs.SelectedIndex=0;
            inputs.SelectedIndexChanged+=(s,e)=>{ ClearPlayback(); info.Text="Record to check this input."; };
            record.Click+=(s,e)=>{
                ClearPlayback();
                try {
                    mic=new MicCapture(inputs.Text);
                    inputs.Enabled=save.Enabled=record.Enabled=false;
                    clock.Restart();
                    timer.Start();
                } catch(Exception ex) { info.Text=ex.Message; }
            };
            timer.Tick+=(s,e)=>{
                try {
                    meter.Value=mic.Poll();
                    info.Text="Listening... "+mic.Summary;
                    if(clock.ElapsedMilliseconds<6000) return;
                    sample=mic.Finish();
                    player=new SoundPlayer(new MemoryStream(sample));
                    test.Enabled=worker!=null;
                    play.Enabled=true;
                    info.Text=mic.Summary+Environment.NewLine+(mic.Rms<0.0001?"Very low or silent. Check mute or change input.":"Play back to verify speech.");
                } catch(Exception ex) { info.Text=ex.Message; }
                timer.Stop();
                mic.Dispose();
                meter.Value=0;
                inputs.Enabled=save.Enabled=record.Enabled=true;
            };
            play.Click+=(s,e)=>{ try { player.Play(); } catch(Exception ex) { info.Text=ex.Message; } };
            test.Click+=async (s,e)=>{
                string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".wav");
                record.Enabled=inputs.Enabled=test.Enabled=false;
                info.Text="Parakeet | Transcribing locally...";
                try {
                    File.WriteAllBytes(path,sample);
                    string text=await System.Threading.Tasks.Task.Run(()=>worker.Transcribe(path,120000));
                    if(!IsDisposed) info.Text="Parakeet | "+(string.IsNullOrWhiteSpace(text)?"No words recognized.":text);
                } catch(Exception ex) { if(!IsDisposed) info.Text=ex.Message; }
                finally {
                    try { File.Delete(path); } catch(IOException) {}
                    if(!IsDisposed) record.Enabled=inputs.Enabled=test.Enabled=true;
                }
            };
            save.Click+=(s,e)=>{ SettingsStore.MicInput=inputs.Text; SettingsStore.Save(); Close(); };
            FormClosed+=(s,e)=>{ timer.Dispose(); if(mic!=null) mic.Dispose(); ClearPlayback(); };
        }
        void ClearPlayback()
        {
            test.Enabled=play.Enabled=false;
            sample=null;
            if(player!=null) { player.Stop(); player.Dispose(); player=null; }
        }
    }
}
