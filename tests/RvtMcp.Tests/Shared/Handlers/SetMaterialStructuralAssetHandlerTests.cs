using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2022 (2026-12-10): any modulus or Poisson ratio failed with "the behavior is isotropic",
// because the handler wrote the XYZ properties of an isotropic asset. The double setters work on 2022 and 2027.
public class SetMaterialStructuralAssetHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Materials/SetMaterialStructuralAssetHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Fact]
    public void Isotropic_moduli_and_poisson_ratio_are_set_through_the_scalar_setters()
    {
        var result = Probe.Value("all");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(30000.0, result.Value<double>("young"));
        Assert.Equal(0.2, result.Value<double>("poisson"));
        Assert.Equal(12500.0, result.Value<double>("shear"));
        Assert.Equal(2400.0, result.Value<double>("density"));
    }

    // The asset double throws like Revit when an XYZ modulus is written while the behavior is isotropic.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum StructuralBehavior { Isotropic, Orthotropic, TransverseIsotropic }
 public enum StructuralAssetClass { Undefined, Basic, Generic, Metal, Concrete, Wood, Liquid, Gas, Plastic }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class ForgeTypeId { public string TypeId; public ForgeTypeId(string id){TypeId=id;} }
 public static class UnitTypeId { public static ForgeTypeId KilogramsPerCubicMeter=new ForgeTypeId("kg"); public static ForgeTypeId Megapascals=new ForgeTypeId("mpa"); }
 public static class UnitUtils { public static double ConvertToInternalUnits(double v, ForgeTypeId u)=>v; }
 public class Element { public ElementId Id; public string Name=""; }
 public class Material : Element { public ElementId StructuralAssetId; }
 public class StructuralAsset {
  public StructuralAsset(string name, StructuralAssetClass c){}
  public StructuralBehavior Behavior; public double Density; public double Young, Poisson, Shear;
  XYZ Guard(){ if(Behavior==StructuralBehavior.Isotropic) throw new InvalidOperationException("the behavior is isotropic."); return null; }
  public XYZ YoungModulus { get=>null; set=>Guard(); } public XYZ PoissonRatio { get=>null; set=>Guard(); } public XYZ ShearModulus { get=>null; set=>Guard(); }
  public void SetYoungModulus(double v){Young=v;} public void SetPoissonRatio(double v){Poisson=v;} public void SetShearModulus(double v){Shear=v;}
 }
 public class PropertySetElement : Element { public static StructuralAsset Last;
  public static PropertySetElement Create(Document d, StructuralAsset a){Last=a;return new PropertySetElement{Id=new ElementId(77)};} }
 public class Transaction : IDisposable { public Transaction(Document d,string n){} public TransactionStatus Start()=>TransactionStatus.Started;
  public TransactionStatus Commit()=>TransactionStatus.Committed; public TransactionStatus RollBack()=>TransactionStatus.RolledBack; public bool HasStarted()=>true; public void Dispose(){} }
 public class Document { public List<Element> Elements=new List<Element>(); public Element GetElement(ElementId id)=>Elements.FirstOrDefault(e=>e.Id.IntegerValue==id.IntegerValue); }
 public class FilteredElementCollector : IEnumerable<Element> { Document D; public FilteredElementCollector(Document d){D=d;}
  public FilteredElementCollector OfClass(Type t)=>this; public IEnumerator<Element> GetEnumerator()=>D.Elements.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document(); doc.Elements.Add(new Material{Id=new ElementId(5),Name="MCP Material"});
  var request=new JObject{["material_id"]=5,["structural_class"]="concrete",["density_kg_per_m3"]=2400,["young_modulus_mpa"]=30000,["poisson_ratio"]=0.2,["shear_modulus_mpa"]=12500};
  var result=new RvtMcp.Plugin.Handlers.SetMaterialStructuralAssetHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},request.ToString());
  var a=PropertySetElement.Last;
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,young=a?.Young,poisson=a?.Poisson,shear=a?.Shear,density=a?.Density});
 }
}
""";
}
