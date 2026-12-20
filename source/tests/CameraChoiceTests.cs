using System;
using PrintDesk;
class CameraChoiceTests {
 static void Expect(bool ok){if(!ok)throw new Exception("Camera policy failed");}
 static void Main(){
  Expect(CameraChoice.Find(new string[0],"usb")==-1);
  Expect(CameraChoice.Find(new[]{"laptop"},"usb")==-1);
  Expect(CameraChoice.Find(new[]{"laptop"},null)==-1);
  Expect(CameraChoice.Find(new[]{"usb","laptop"},"usb")==0);
  Expect(CameraChoice.Find(new[]{"laptop","usb"},"usb")==1);
  Expect(!CameraChoice.Retry("usb","laptop",true,0));
  Expect(!CameraChoice.Retry("usb","usb",false,0));
  Expect(!CameraChoice.Retry(null,null,true,0));
  Expect(!CameraChoice.Retry("usb","usb",true,3));
  Expect(CameraChoice.Retry("usb","usb",true,2));
  Console.WriteLine("Camera selection and preview retry policy passed (10 checks).");
 }
}
