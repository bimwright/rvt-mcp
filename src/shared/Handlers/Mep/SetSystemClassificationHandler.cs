using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// set_system_classification — Add MEP elements to an existing duct/piping system,
    /// or (when system_id is omitted) report each element's current system membership
    /// read-only via connector inspection. Membership is read from connector.MEPSystem:
    /// MechanicalSystem.Elements stays empty on real models, so it is not a membership
    /// signal. duct/pipe elements (MEPCurve) are assigned to systems by their physical
    /// connections, so already-connected elements are reported, never re-added.
    /// </summary>
    public class SetSystemClassificationHandler : IRevitCommand
    {
        public string Name => "set_system_classification";

        public string Description =>
            "Add MEP elements to an existing mechanical (duct) or piping system, or report current " +
            "system membership. Provide element_ids (MEP element ElementIds). Supply system_id to add " +
            "those elements to the target MechanicalSystem or PipingSystem inside a transaction: " +
            "elements whose connectors already belong to a system are reported as already_member " +
            "(or failed with the connector system id when it is a different system), and only free " +
            "connectors of the matching domain are added, with the connector membership re-read to " +
            "confirm the add took effect. Omit system_id for a read-only report of each element's " +
            "current system membership (no transaction).";

        public string ParametersSchema => @"{""type"":""object"",""required"":[""element_ids""],""properties"":{""element_ids"":{""type"":""array"",""items"":{""type"":""integer""},""description"":""MEP element ElementIds to add to the system.""},""system_id"":{""type"":""integer"",""description"":""Target MechanicalSystem or PipingSystem ElementId. If omitted, the handler only reports current membership (read-only).""}}}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Newtonsoft.Json.JsonException ex)
            {
                return CommandResult.Fail("Invalid JSON parameters: " + ex.Message);
            }

            if (!TryReadIdArray(request, "element_ids", out var elementIds, out var idError))
                return CommandResult.Fail(idError);
            if (elementIds.Count == 0)
                return CommandResult.Fail("element_ids array is required and must not be empty.");

            var systemIdToken = request["system_id"];
            bool hasSystemId = systemIdToken != null && systemIdToken.Type != JTokenType.Null;

            if (!hasSystemId)
                return ReportMembership(doc, elementIds);

            if (systemIdToken.Type != JTokenType.Integer)
                return CommandResult.Fail("system_id must be an integer.");

            long systemId = systemIdToken.Value<long>();
            if (!RevitCompat.CanRepresentElementId(systemId))
                return CommandResult.Fail("system_id " + RevitCompat.ElementIdRangeError(systemId));

            return AddToSystem(doc, elementIds, systemId);
        }

        /// <summary>
        /// Read-only branch: inspect each element's connectors and report the system(s)
        /// it currently belongs to. No transaction.
        /// </summary>
        private static CommandResult ReportMembership(Document doc, List<long> elementIds)
        {
            var alreadyMember = new List<string>();
            var failed = new List<object>();

            foreach (var id in elementIds)
            {
                string idText = id.ToString(CultureInfo.InvariantCulture);
                try
                {
                    var element = doc.GetElement(RevitCompat.ToElementId(id));
                    if (element == null)
                    {
                        failed.Add(new { element_id = idText, error = "Element not found." });
                        continue;
                    }

                    var cm = GetConnectorManager(element);
                    if (cm == null)
                    {
                        failed.Add(new { element_id = idText, error = "Element has no MEP connectors." });
                        continue;
                    }

                    var systemNames = new List<string>();
                    var systemIds = new List<string>();
                    var seen = new HashSet<long>();
                    try
                    {
                        foreach (Connector connector in cm.Connectors)
                        {
                            MEPSystem sys = null;
                            try { sys = connector.MEPSystem; }
                            catch { }
                            if (sys == null) continue;

                            long sysId = RevitCompat.GetId(sys.Id);
                            if (!seen.Add(sysId)) continue;
                            systemIds.Add(sysId.ToString(CultureInfo.InvariantCulture));
                            systemNames.Add(sys.Name ?? "");
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new { element_id = idText, error = "Failed to read connectors: " + ex.Message });
                        continue;
                    }

                    if (seen.Count == 0)
                    {
                        failed.Add(new { element_id = idText, error = "Element is not assigned to any MEP system." });
                        continue;
                    }

                    // Element already belongs to a system — report it as a current member.
                    alreadyMember.Add(idText + " -> " + string.Join(", ", systemIds.Select((s, i) => s + " (" + systemNames[i] + ")")));
                }
                catch (Exception ex)
                {
                    failed.Add(new { element_id = idText, error = ex.Message });
                }
            }

            return CommandResult.Ok(new
            {
                system_id = (string)null,
                system_name = (string)null,
                added = new List<string>(),
                already_member = alreadyMember,
                failed = failed,
                dry_report = true,
                error = (string)null
            });
        }

        /// <summary>
        /// Write branch: resolve the target MechanicalSystem / PipingSystem and add the
        /// elements to it inside a transaction.
        /// </summary>
        private static CommandResult AddToSystem(Document doc, List<long> elementIds, long systemId)
        {
            ElementId systemElementId;
            try
            {
                systemElementId = RevitCompat.ToElementId(systemId);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return CommandResult.Fail(ex.Message);
            }

            var systemElement = doc.GetElement(systemElementId);
            if (systemElement == null)
                return CommandResult.Fail($"No element found with id {systemId}.");

            var mechSystem = systemElement as MechanicalSystem;
            var pipeSystem = systemElement as PipingSystem;
            if (mechSystem == null && pipeSystem == null)
                return CommandResult.Fail(
                    $"Element {systemId} is not a MechanicalSystem or PipingSystem (found {systemElement.GetType().Name}).");

            string systemName = systemElement.Name ?? "";
            string systemIdText = systemId.ToString(CultureInfo.InvariantCulture);
            Domain targetDomain = mechSystem != null ? Domain.DomainHvac : Domain.DomainPiping;

            var added = new List<string>();
            var alreadyMember = new List<string>();
            var failed = new List<object>();

            using (var tx = new Transaction(doc, "RvtMcp: set system classification"))
            {
                tx.Start();

                foreach (var id in elementIds)
                {
                    string idText = id.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        var element = doc.GetElement(RevitCompat.ToElementId(id));
                        if (element == null)
                        {
                            failed.Add(new { element_id = idText, error = "Element not found." });
                            continue;
                        }

                        // MEP systems are built from connectors, not elements:
                        // MechanicalSystem/PipingSystem.Add takes a ConnectorSet.
                        ConnectorManager connMgr = null;
                        try
                        {
                            if (element is MEPCurve)
                                connMgr = ((MEPCurve)element).ConnectorManager;
                            else if (element is FamilyInstance)
                            {
                                var mepModel = ((FamilyInstance)element).MEPModel;
                                if (mepModel != null) connMgr = mepModel.ConnectorManager;
                            }
                        }
                        catch { }

                        if (connMgr == null)
                        {
                            failed.Add(new { element_id = idText, error = "Element has no MEP connectors; cannot add it to a system." });
                            continue;
                        }

                        // True membership on real models lives on the connectors: MechanicalSystem.Elements
                        // stays empty even for physically connected ducts, while connector.MEPSystem is
                        // set by the physical connection. Membership is therefore read per connector.
                        var systemIds = new List<long>();
                        var freeConnectors = new List<Connector>();
                        var hasEndInDomain = false;
                        CollectConnectorState(connMgr, targetDomain, systemIds, freeConnectors, ref hasEndInDomain);

                        if (systemIds.Count > 0)
                        {
                            // Some connector already belongs to a system.
                            if (systemIds.Contains(systemId))
                            {
                                alreadyMember.Add(idText + " -> " + systemIdText);
                                continue;
                            }

                            // Belongs to a different system: for ducts/pipes the physical connection,
                            // not this tool, defines the assignment, so adding free connectors would
                            // silently no-op or be rejected by Revit. Report instead of pretending.
                            failed.Add(new
                            {
                                element_id = idText,
                                error = "Element is already assigned to another system (connector system id " +
                                        string.Join(", ", systemIds.Select(s => s.ToString(CultureInfo.InvariantCulture))) +
                                        "). Duct/pipe elements join a system through physical connections; connect them to the network instead."
                            });
                            continue;
                        }

                        if (!hasEndInDomain)
                        {
                            failed.Add(new { element_id = idText, error = "Element has no End connector in the target system domain (" + targetDomain + "); not added." });
                            continue;
                        }

                        if (freeConnectors.Count == 0)
                        {
                            // All End connectors are physically connected: on MEPCurve the system
                            // assignment follows the physical connection, so there is nothing this
                            // tool can add without changing connectivity.
                            failed.Add(new
                            {
                                element_id = idText,
                                error = "Element has no free connector: every connector in the target domain is already used by a physical connection. Connect the element to the target network instead."
                            });
                            continue;
                        }

                        try
                        {
                            if (mechSystem != null)
                                mechSystem.Add(connMgr.Connectors);
                            else
                                pipeSystem.Add(connMgr.Connectors);

                            // Revit's Add can report success while leaving MEPCurve membership
                            // unchanged (silent no-op). Verify on the connectors themselves.
                            var verifyIds = new List<long>();
                            var verifyFree = new List<Connector>();
                            var verifyHasEnd = false;
                            CollectConnectorState(connMgr, targetDomain, verifyIds, verifyFree, ref verifyHasEnd);

                            if (verifyIds.Contains(systemId))
                            {
                                added.Add(idText);
                            }
                            else if (verifyIds.Count > 0)
                            {
                                failed.Add(new
                                {
                                    element_id = idText,
                                    error = "Revit assigned the element to system id " +
                                             string.Join(", ", verifyIds.Select(s => s.ToString(CultureInfo.InvariantCulture))) +
                                             " instead of the requested " + systemIdText + "."
                                });
                            }
                            else
                            {
                                failed.Add(new
                                {
                                    element_id = idText,
                                    error = "Revit accepted the add but the element still reports no system membership; the assignment did not take effect."
                                });
                            }
                        }
                        catch (Exception ex)
                        {
                            failed.Add(new
                            {
                                element_id = idText,
                                error = "Revit rejected the add (element may lack a free connector of the matching domain): " + ex.Message
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new { element_id = idText, error = ex.Message });
                    }
                }

                var status = tx.Commit();
                if (status != TransactionStatus.Committed)
                    return CommandResult.Fail("Revit did not commit the system classification. Transaction status: " + status);
            }

            return CommandResult.Ok(new
            {
                system_id = systemIdText,
                system_name = systemName,
                added = added,
                already_member = alreadyMember,
                failed = failed,
                dry_report = false,
                error = (string)null
            });
        }

        private static ConnectorManager GetConnectorManager(Element el)
        {
            try
            {
                if (el is MEPCurve curve)
                    return curve.ConnectorManager;

                if (el is FamilyInstance fi)
                    return fi.MEPModel?.ConnectorManager;
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Reads the connector-level system state of one element: which systems its connectors
        /// already belong to, which End connectors in the target domain are still free, and whether
        /// it has any End connector in the target domain at all.
        /// </summary>
        private static void CollectConnectorState(ConnectorManager connMgr, Domain targetDomain, List<long> systemIds, List<Connector> freeConnectors, ref bool hasEndInDomain)
        {
            ConnectorSet connectors = null;
            try { connectors = connMgr.Connectors; } catch { }
            if (connectors == null) return;

            foreach (Connector connector in connectors)
            {
                try
                {
                    if (connector.ConnectorType != ConnectorType.End || connector.Domain != targetDomain)
                        continue;

                    hasEndInDomain = true;

                    MEPSystem sys = null;
                    try { sys = connector.MEPSystem; } catch { }
                    if (sys != null)
                    {
                        long sysId = RevitCompat.GetId(sys.Id);
                        if (!systemIds.Contains(sysId)) systemIds.Add(sysId);
                        continue;
                    }

                    if (!connector.IsConnected)
                        freeConnectors.Add(connector);
                }
                catch { }
            }
        }

        private static bool TryReadIdArray(JObject request, string propertyName, out List<long> ids, out string error)
        {
            ids = new List<long>();
            error = null;

            var token = request[propertyName];
            if (token == null || token.Type == JTokenType.Null)
            {
                error = propertyName + " array is required.";
                return false;
            }

            if (token.Type != JTokenType.Array)
            {
                error = propertyName + " must be an array of integers.";
                return false;
            }

            var array = (JArray)token;
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i].Type != JTokenType.Integer)
                {
                    error = propertyName + "[" + i.ToString(CultureInfo.InvariantCulture) + "] must be an integer.";
                    return false;
                }

                var id = array[i].Value<long>();
                if (!RevitCompat.CanRepresentElementId(id))
                {
                    error = propertyName + "[" + i.ToString(CultureInfo.InvariantCulture) + "] " + RevitCompat.ElementIdRangeError(id);
                    return false;
                }

                ids.Add(id);
            }

            return true;
        }
    }
}
