using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>Fills the library of a demo. The vendor and the devices are made up, and each file says so, so that nobody takes one for real.</summary>
internal static class DemoLibrary
{
    private const string Author = "Demo";

    private static byte[] Read(string name)
    {
        var program = typeof(DemoLibrary).Assembly;
        // A build on Windows names them with \ between the folders.
        var stored = program.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/') == "demo/" + name) ?? throw new InvalidOperationException($"The demo lacks {name}.");
        using var file = program.GetManifestResourceStream(stored)!;
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        return copy.ToArray();
    }

    public static void Fill(Repository library, string visitor)
    {
        // Returns the device and the revision.
        (string Device, string Revision) Add(string folder, string name, string notes)
        {
            var result = library.Import([new InputFile(name, Read($"{folder}/{name}"))], new ImportOptions { Author = Author, Notes = notes })[0];
            return (result.DeviceId ?? throw new InvalidOperationException($"{name} could not be added: {result.Message}"), result.RevisionId!);
        }
        void Picture(string device, string name) => library.AddPicture(device, name + ".png", Read($"pictures/{name}.png"), "Drawing of a made-up device", Author);

        var io = Add("1", "DEMOFFF1.gsd", "First release");
        var valves = Add("1", "DEMOFFF2.gsd", "First release");
        var drive = Add("1", "DEMO_Drive_D22.eds", "First release");
        var encoder = Add("1", "DEMO_Encoder_E13.eds", "First release");
        var level = Add("1", "DEMO-Level-L30-20240122-IODD1.1.xml", "First release");
        var temperature = Add("1", "DEMO-Temperature-T10-20240610-IODD1.1.xml", "First release");
        var station = Add("1", "GSDML-V2.43-DemoWorks-Station-S20-20241104.xml", "First release");

        // Changes made by people, each based on a version of the vendor's file or on an earlier change of it.
        string Edit(string revision, string from, string to, string notes, string author, bool major = false)
        {
            var text = library.GetText(library.GetRevision(revision)).Text;
            return library.SaveText(revision, text.Contains(from) ? text.Replace(from, to) : throw new InvalidOperationException($"The demo cannot make the change \"{notes}\"."), notes, author, major).Id;
        }

        // Made before the newer files are there, so that it shows what a project does then.
        var me = new Viewer(visitor, false);
        var project = library.CreateProject(new ProjectChanges { Name = "Demo filling line", Number = "DEMO-001", Customer = "Example customer", Site = "Example site", Area = "Filling", Plc = "PLC1", Description = "An example. Update the files, add devices, or save a version." }, me).Id;
        library.AddDevicesToProject(project, [io.Device, drive.Device, level.Device], me);
        library.SaveVersion(project, true, "As ordered", me);

        var newIo = Add("2", "DEMOFFF1.gsd", "More modules, and DPV1");
        var newDrive = Add("2", "DEMO_Drive_D22.eds", "Faster cycle, and a deceleration time");
        var latestIo = Add("3", "DEMOFFF1.gsd", "Counter module, and longer diagnosis");
        Add("2", "DEMO-Level-L30-20250519-IODD1.1.xml", "Longer range, and a switch delay");

        Picture(io.Device, "remote-io"); Picture(valves.Device, "valve-island"); Picture(drive.Device, "drive"); Picture(encoder.Device, "encoder");
        Picture(level.Device, "level"); Picture(temperature.Device, "temperature"); Picture(station.Device, "station");
        library.AddDocument(io.Device, "DEMO-R8-manual.md", Read("manual.md"), "Example manual", Author);
        library.UpdateDevice(io.Device, new DeviceChanges { Notes = "**Try it:** choose *Edit* beside the current file, change a value and save it. Then select two revisions and compare them.\n\n- Set the address before you turn the supply on.\n- Revision V1.1 needs firmware V1.2 or later, and V2.0 needs new hardware. Machines with older parts keep their version, so each version has community versions of its own." }, Author);
        library.SetCompatibility(newIo.Revision, new CompatibilityChanges(null, "V1.2 or later"), Author);
        library.SetCompatibility(latestIo.Revision, new CompatibilityChanges(null, "V2.0 or later"), Author);
        library.SetTrust([newIo.Revision, latestIo.Revision, newDrive.Revision], TrustStates.Verified, "An example of a checked file", Author, true);

        // Several versions of the vendor's file stay in use, and each one has community versions of its own.
        var slower = Edit(io.Revision, "Min_Slave_Intervall = 10", "Min_Slave_Intervall = 20", "Slower, for an old controller", "Demo, commissioning");
        Edit(slower, "Max_Diag_Data_Len = 16", "Max_Diag_Data_Len = 32", "Longer diagnosis as well", "Demo, workshop");
        Edit(newIo.Revision, "DEMO 2 analogue inputs", "DEMO 2 analogue inputs 4-20 mA", "Clearer name for the analogue module", "Demo, workshop");
        Edit(drive.Revision, "\"Acceleration time\",\"0.1 s\",\"\",1,6000,50", "\"Acceleration time\",\"0.1 s\",\"\",1,6000,100", "Gentler start for the old conveyor", "Demo, commissioning");
        var gentle = Edit(newDrive.Revision, "\"Acceleration time\",\"0.1 s\",\"\",1,6000,50", "\"Acceleration time\",\"0.1 s\",\"\",1,6000,80", "Gentler start", "Demo, commissioning");
        Edit(gentle, "0,3000,0", "0,1500,0", "Half speed at most, for a new gearbox", "Demo, workshop", major: true);

        // Two people changed the same version at the same time.
        Edit(valves.Revision, "Max_Diag_Data_Len = 16", "Max_Diag_Data_Len = 32", "Longer diagnosis", "Demo, workshop");
        Edit(valves.Revision, "Min_Slave_Intervall = 6", "Min_Slave_Intervall = 20", "Slower, for an old controller", "Demo, commissioning");
    }
}
