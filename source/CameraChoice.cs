using System;
using System.Collections.Generic;
namespace PrintDesk {
 internal static class CameraChoice {
  internal static int Find(IList<string> ids,string preferred){
   if(String.IsNullOrWhiteSpace(preferred))return -1;
   for(int i=0;i<ids.Count;i++)if(String.Equals(ids[i],preferred,StringComparison.Ordinal))return i;
   return -1;
  }
  internal static bool Retry(string expected,string actual,bool allowed,int attempts){
   return allowed && attempts<3 && !String.IsNullOrWhiteSpace(expected) && String.Equals(expected,actual,StringComparison.Ordinal);
  }
 }
}
