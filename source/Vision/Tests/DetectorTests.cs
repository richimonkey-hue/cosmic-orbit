using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using CosmicOrbit.Vision;

internal static class DetectorTests
{
    private static int checks;
    private static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
    private static void Near(double actual,double expected,string why){Check(Math.Abs(actual-expected)<.00001,why+": "+actual+" != "+expected);}
    private static void Reject<T>(Action action) where T:Exception{try{action();}catch(T){checks++;return;}throw new Exception("Expected "+typeof(T).Name);}
    private static string ReadLine(Process child){Task<string> next=Task.Run(()=>child.StandardOutput.ReadLine());if(!next.Wait(30000))throw new Exception("Helper response timeout");if(next.Result==null)throw new Exception("Helper exited before response");return next.Result;}
    public static int Main(string[] args)
    {
        string model=Path.GetFullPath(args[0]),helper=Path.GetFullPath(args[1]),folder=Path.GetFullPath(args[2]);Directory.CreateDirectory(folder);
        var json=new JavaScriptSerializer();var scores=new Dictionary<string,double>();
        try{
            const int plane=416*416;
            float[] red=LocalFailureDetector.PreprocessBgr(new byte[]{0,0,255},1,1,3);
            Check(red.Length==3*plane,"Wrong tensor length");Near(red[0],1,"Red RGB channel");Near(red[plane],0,"Green RGB channel");Near(red[2*plane],0,"Blue RGB channel");
            float[] blue=LocalFailureDetector.PreprocessBgr(new byte[]{255,0,0},1,1,3);Near(blue[0],0,"Blue frame red channel");Near(blue[2*plane],1,"Blue frame blue channel");
            byte[] corners={0,0,255,0,255,0,244,244,255,0,0,255,255,255,244,244};
            float[] four=LocalFailureDetector.PreprocessBgr(corners,2,2,8);
            Near(four[0],1,"Top-left red");Near(four[415],0,"Top-right red");Near(four[plane+415],1,"Top-right green");Near(four[2*plane+415*416],1,"Bottom-left blue");Near(four[plane-1],1,"Bottom-right red");
            Near(four[208*416+208],128.0/255,"Bilinear center red");Near(four[plane+208*416+208],128.0/255,"Bilinear center green");Near(four[2*plane+208*416+208],128.0/255,"Bilinear center blue");
            Check(four.All(f=>!Single.IsNaN(f)&&!Single.IsInfinity(f)&&f>=0&&f<=1),"Invalid normalized tensor");
            Reject<InvalidDataException>(()=>LocalFailureDetector.PreprocessBgr(new byte[3],2,1,6));
            Reject<InvalidDataException>(()=>LocalFailureDetector.PreprocessBgr(new byte[3],0,1,3));
            string color=Path.Combine(folder,"synthetic color corners.png");using(var bmp=new Bitmap(2,2)){bmp.SetPixel(0,0,Color.Red);bmp.SetPixel(1,0,Color.Lime);bmp.SetPixel(0,1,Color.Blue);bmp.SetPixel(1,1,Color.White);bmp.Save(color,ImageFormat.Png);}
            float[] decoded=LocalFailureDetector.ReadImageTensor(color);foreach(int i in new[]{0,415,415*416,plane-1,plane,plane+415,2*plane+415*416})Near(decoded[i],four[i],"Decoded image row/channel "+i);
            string black=Path.Combine(folder,"synthetic-black.jpg"),white=Path.Combine(folder,"synthetic-white.png");using(var bmp=new Bitmap(640,480)){using(var graphics=Graphics.FromImage(bmp))graphics.Clear(Color.Black);bmp.Save(black,ImageFormat.Jpeg);using(var graphics=Graphics.FromImage(bmp))graphics.Clear(Color.White);bmp.Save(white,ImageFormat.Png);}
            Reject<InvalidDataException>(()=>LocalFailureDetector.ReadImageTensor(@"\\nonexistent\private\image.jpg"));
            string empty=Path.Combine(folder,"empty.jpg");File.WriteAllBytes(empty,new byte[0]);Reject<InvalidDataException>(()=>LocalFailureDetector.ReadImageTensor(empty));
            string badModel=Path.Combine(folder,"wrong-model.onnx");File.WriteAllBytes(badModel,new byte[]{1});Reject<InvalidDataException>(()=>LocalFailureDetector.VerifyModel(badModel));
            using(var wrong=File.Create(badModel))wrong.SetLength(LocalFailureDetector.ModelBytes);Reject<InvalidDataException>(()=>LocalFailureDetector.VerifyModel(badModel));File.Delete(badModel);
            float[] boxes=new float[845*4],confs=new float[845];
            Action<int,float,float,float,float,float> box=delegate(int i,float x1,float y1,float x2,float y2,float conf){boxes[i*4]=x1;boxes[i*4+1]=y1;boxes[i*4+2]=x2;boxes[i*4+3]=y2;confs[i]=conf;};
            box(0,.1f,.1f,.9f,.9f,.9f);box(1,.11f,.11f,.89f,.89f,.8f);box(2,0,0,.15f,.15f,.7f);box(3,-.2f,.2f,.1f,.5f,.6f);box(4,2,2,3,3,.99f);double maximum;
            var result=LocalFailureDetector.Decode(boxes,confs,out maximum);Near(maximum,.9,"Maximum valid confidence");Check(result.Count==3,"NMS did not suppress duplicate");Check(result[0].confidence>result[1].confidence,"NMS sort");Check(result.All(b=>b.x1>=0&&b.y1>=0&&b.x2<=1&&b.y2<=1),"Clipping failed");
            confs[0]=Single.NaN;Reject<InvalidDataException>(()=>LocalFailureDetector.Decode(boxes,confs,out maximum));confs[0]=.9f;boxes[0]=Single.PositiveInfinity;Reject<InvalidDataException>(()=>LocalFailureDetector.Decode(boxes,confs,out maximum));
            Reject<InvalidDataException>(()=>LocalFailureDetector.Decode(new float[4],new float[1],out maximum));
            boxes=new float[845*4];confs=new float[845];box(0,.1f,.1f,.2f,.2f,.03f);result=LocalFailureDetector.Decode(boxes,confs,out maximum);Near(maximum,.03,"Low confidence preserved");Check(result.Count==0,"Low-score box export threshold");
            using(var detector=new LocalFailureDetector(model)){
                foreach(string image in new[]{black,white,color}){var actual=detector.Analyze(image,Path.GetFileName(image));Check(actual.ok&&actual.score>=0&&actual.score<=1,"Real model inference failed");scores[Path.GetFileName(image)]=actual.score;Console.WriteLine("INFERENCE "+Path.GetFileName(image)+" score="+actual.score+" elapsedMs="+actual.elapsedMs);}
                Check(scores[Path.GetFileName(black)]<.02,"Unexpected blank black baseline");
                Reject<FileNotFoundException>(()=>detector.Analyze(Path.Combine(folder,"missing.jpg"),"missing"));
            }
            using(var child=new Process()){
                child.StartInfo=new ProcessStartInfo(helper,"--model \""+model+"\" --serve"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};child.Start();
                var ready=json.Deserialize<Dictionary<string,object>>(ReadLine(child));Check((bool)ready["ready"],"Helper did not report ready");
                child.StandardInput.WriteLine(json.Serialize(new{id="first",imagePath=black}));child.StandardInput.Flush();var reply=json.Deserialize<Dictionary<string,object>>(ReadLine(child));Check((bool)reply["ok"]&&(string)reply["id"]=="first","JSON success correlation");
                child.StandardInput.WriteLine(json.Serialize(new{id="missing",imagePath=Path.Combine(folder,"missing.jpg")}));child.StandardInput.Flush();reply=json.Deserialize<Dictionary<string,object>>(ReadLine(child));Check(!(bool)reply["ok"]&&(string)reply["id"]=="missing"&&!reply.ContainsKey("score"),"Error must not invent zero-score safety");
                child.StandardInput.WriteLine(json.Serialize(new{id="again",imagePath=white}));child.StandardInput.Flush();reply=json.Deserialize<Dictionary<string,object>>(ReadLine(child));Check((bool)reply["ok"]&&(string)reply["id"]=="again","Helper did not recover after invalid request");
                child.StandardInput.WriteLine("{\"id\":\"bye\",\"operation\":\"shutdown\"}");child.StandardInput.Flush();reply=json.Deserialize<Dictionary<string,object>>(ReadLine(child));Check((bool)reply["stopped"],"Graceful shutdown reply");Check(child.WaitForExit(10000)&&child.ExitCode==0,"Helper did not close cleanly");
            }
            var report=new{passed=true,checks=checks,modelSha256=LocalFailureDetector.ModelSha256,modelBytes=LocalFailureDetector.ModelBytes,syntheticScores=scores,camera_accessed=false,printer_accessed=false,cloud_uploads=false,accuracy_benchmark=false};File.WriteAllText(Path.Combine(folder,"results.json"),json.Serialize(report));Console.WriteLine("ALL "+checks+" VISION CHECKS PASSED. Synthetic images only; no accuracy claim.");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);File.WriteAllText(Path.Combine(folder,"results.json"),json.Serialize(new{passed=false,checks=checks,error=ex.ToString(),camera_accessed=false,printer_accessed=false}));return 1;}
    }
}
