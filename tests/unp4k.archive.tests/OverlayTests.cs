using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using unp4k.archive.Vfs;
using Xunit;

namespace unp4k.archive.tests;

public class OverlayTests
{
	private sealed class Folder : VfsFolder
	{
		private readonly String _name;
		public List<VfsFolder> FolderList { get; } = new();
		public List<VfsFile> FileList { get; } = new();

		public Folder(String name, VfsFolder? parent) : base(parent) => this._name = name;
		public override String Name => this._name;
		public override IReadOnlyList<VfsFolder> Folders => this.FolderList;
		public override IReadOnlyList<VfsFile> Files => this.FileList;

		public Folder Sub(String name)
		{
			var folder = new Folder(name, this);
			this.FolderList.Add(folder);
			return folder;
		}

		public File Add(String name)
		{
			var file = new File(name, this);
			this.FileList.Add(file);
			return file;
		}
	}

	private sealed class File : VfsFile
	{
		private readonly String _name;
		public File(String name, VfsFolder parent) : base(parent) => this._name = name;
		public override String Name => this._name;
		public override Int64 Size => 0;
		public override Stream Open() => new MemoryStream();
	}

	[Fact]
	public void BlendsATreeIntoAFolder()
	{
		// The archive: Data/Libs/Config/a.xml, Data/Objects/ship.cga, Data/Libs/Foundry/Records/shared.xml
		var archive = new Folder("Data.p4k", null);
		var data = archive.Sub("Data");
		var libs = data.Sub("Libs");
		libs.Sub("Config").Add("a.xml");
		var archiveShared = libs.Sub("Foundry").Sub("Records").Add("shared.xml");
		data.Sub("Objects").Add("ship.cga");

		// The database: libs/foundry/records/{shared.xml, entities/ship.xml}
		var database = new Folder("Game2.dcb", null);
		var records = database.Sub("libs").Sub("foundry").Sub("records");
		records.Add("shared.xml");
		var record = records.Sub("entities").Add("ship.xml");

		var root = OverlayFolder.Create(archive, new Dictionary<String, VfsFolder> { ["Data"] = database });

		var blendedData = (OverlayFolder)root.FindFolder("Data")!;
		Assert.True(blendedData.IsMerged);
		Assert.Equal(new[] { "Libs", "Objects" }, blendedData.Folders.Select(f => f.Name));

		// Folders with the same name (in any case) merge; the archive's name is shown
		var blendedLibs = (OverlayFolder)blendedData.FindFolder("libs")!;
		Assert.Equal("Libs", blendedLibs.Name);
		Assert.Equal(new[] { "Config", "Foundry" }, blendedLibs.Folders.Select(f => f.Name));

		// A file in both comes from the archive; folders only in the database are marked so
		var blendedRecords = (OverlayFolder)blendedLibs.FindFolder("Foundry")!.FindFolder("Records")!;
		Assert.Same(archiveShared, blendedRecords.Files.Single());
		var entities = (OverlayFolder)blendedRecords.FindFolder("entities")!;
		Assert.True(entities.IsSecondaryOnly);
		Assert.Same(record, entities.Files.Single());

		// Paths stay in the blended tree, and real folders map back into it
		Assert.Equal("Data.p4k/Data/Libs/Foundry/Records/entities", entities.FullPath);
		Assert.Same(entities, root.Find(record.Parent!));
		Assert.Same(blendedData.FindFolder("Objects"), root.Find(data.FindFolder("Objects")!));
		Assert.Same(root, root.Find(archive));
	}
}
