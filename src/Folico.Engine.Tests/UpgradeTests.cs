using Folico.Engine;
using Xunit;
using System.Text.Json;

namespace Folico.Engine.Tests;

public class UpgradeTests
{
    [Fact]
    public async Task LegacyAndExclusionRoundTrip()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var old = Directory.CreateDirectory(Path.Combine(root,"FolderIconManager")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(old,"Data")).FullName;
        var converted = Directory.CreateDirectory(Path.Combine(old,"Icons","Converted")).FullName;
        var games = Directory.CreateDirectory(Path.Combine(root,"games")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(games,"[测试] 日本語")).FullName;
        var folder2 = Directory.CreateDirectory(Path.Combine(games,"local")).FullName;
        var manual = Directory.CreateDirectory(Path.Combine(games,"manual")).FullName;
        var def = Directory.CreateDirectory(Path.Combine(games,"default")).FullName;
        string newData = Path.Combine(root,"new");
        var writer = new FolderIconWriter();
        var lib = new ConvertedIconLibrary(Path.Combine(newData,"icons"));
        var exclusions = new ExclusionLibrary(newData);
        var a = FolderStyleComposer.ComposeIco(FolderStyleComposer.BuiltInCategoryPresets[0].Style);
        var b = FolderStyleComposer.ComposeIco(FolderStyleComposer.BuiltInCategoryPresets[4].Style);
        var icon = Path.Combine(converted,"a--1234567812345678.ico");
        File.WriteAllBytes(icon,a);
        var local = Path.Combine(folder2,".folder-icon-manager-ABCDEF1234567890.ico");
        File.WriteAllBytes(local,b);
        File.WriteAllText(Path.Combine(folder,"desktop.ini"),"[.ShellClassInfo]\r\nIconResource="+Path.GetRelativePath(folder,icon)+",0\r\nInfoTip=keep");
        File.WriteAllText(Path.Combine(folder2,"desktop.ini"),"[.ShellClassInfo]\r\nIconResource="+Path.GetFileName(local)+",0");
        File.WriteAllText(Path.Combine(data,"folder-preferences.json"),JsonSerializer.Serialize(new Dictionary<string,int>{{folder,2},{folder2,1},{manual,2},{def,3}}));
        var plan = LegacyMigration.Analyze(old,[games]);
        Assert.Equal(2,plan.Rows.Count(r=>r.Action==LegacyAction.Copy));
        Assert.Single(plan.Rows,r=>r.Action==LegacyAction.ProtectManual);
        Assert.Single(plan.Rows,r=>r.Action==LegacyAction.KeepDefault);
        var report = await LegacyMigration.ApplyAsync(plan,newData,writer,lib,exclusions);
        Assert.Empty(report.Errors);
        Assert.True(File.Exists(icon));
        Assert.Equal(1,report.Imported);
        Assert.True(writer.Inspect(folder).IsManaged);
        Assert.True(File.Exists(Path.Combine(folder2,FolderIconWriter.StableIconFileName)));
        Assert.DoesNotContain(LegacyMigration.Analyze(old,[games]).Rows,r=>r.Action==LegacyAction.Copy);
        exclusions.AddFromIco(null,File.ReadAllBytes(writer.Inspect(folder).ResolvedIconPath!));
        var scanner = new IconScanner();
        Assert.Null(scanner.FindBestNonExcluded(folder,exclusions));
        File.WriteAllBytes(Path.Combine(folder,"other.ico"),b);
        Assert.NotNull(scanner.FindBestNonExcluded(folder,exclusions));
        Assert.True((await writer.RestoreDefaultAsync(folder)).Ok);
        Assert.False(writer.Inspect(folder).HasIcon);
        Assert.Contains("InfoTip=keep",File.ReadAllText(Path.Combine(folder,"desktop.ini")));
        foreach (var file in Directory.GetFiles(root,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal);
        foreach (var d in Directory.GetDirectories(root,"*",SearchOption.AllDirectories)) File.SetAttributes(d,FileAttributes.Directory);
        Directory.Delete(root,true);
    }

    [Fact]
    public void AllEightLayoutsRenderAndIgnoreDuplicateInput()
    {
        var images = FolderStyleComposer.GetDemoThumbnails().Take(4).Select(t=>t.PngBytes).ToArray();
        var layouts = Enum.GetValues<FolderPeekLayout>().Where(x=>x!=FolderPeekLayout.CategoryOnly).ToArray();
        Assert.Equal(8, layouts.Length);
        foreach (var shell in new[]{FolderShellStyle.FluentGlass,FolderShellStyle.ClassicSoft,FolderShellStyle.FlatBorder,FolderShellStyle.DarkNeon})
        {
            var renders = layouts.Select(layout=>FolderStyleComposer.ComposePreviewPng(new(shell,layout),images)).ToArray();
            Assert.Equal(8,renders.DistinctBy(x=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(x))).Count());
        }
        var style = new FolderStyleConfig(Layout:FolderPeekLayout.Grid4);
        Assert.Equal(FolderStyleComposer.ComposePreviewPng(style,[images[0]]),FolderStyleComposer.ComposePreviewPng(style,[images[0],images[0]]));
    }
}
