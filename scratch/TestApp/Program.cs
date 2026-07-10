using System;
using System.Collections.Generic;
using System.IO;
using CoreEmbed.Services;

class Program
{
    static void Main()
    {
        string rdlXmlPath = @"D:\Download\FrightTemplate.rdl";
        if (!File.Exists(rdlXmlPath))
        {
            Console.WriteLine($"Error: Template file not found at {rdlXmlPath}");
            return;
        }

        string originalXml = File.ReadAllText(rdlXmlPath);

        var renames = new Dictionary<string, string>
        {
            { "Title", "Book Title" },
            { "PublishDate", "Release Date" },
            { "PageCount", "Number of Pages" }
        };

        // 1. Test first-time patch (starting from master template, previousMappings is null)
        string patchedXml = RdlPatchService.ApplyRdlPatches(originalXml, renames, null);

        bool success = true;

        // Verify Title patches
        success &= AssertContains(patchedXml, "<Field Name=\"Book_Title\">", "Title field name in Fields");
        success &= AssertContains(patchedXml, "<DataField>Book_Title</DataField>", "Title datafield in Fields");
        success &= AssertContains(patchedXml, "=Fields!Book_Title.Value", "Title field expression");
        success &= AssertContains(patchedXml, "<Column Name=\"Book_Title\"", "Title column name in QueryDesignerState");
        success &= AssertContains(patchedXml, "<Value>Book Title</Value>", "Title literal header textbox value");

        // Verify PublishDate patches
        success &= AssertContains(patchedXml, "<Field Name=\"Release_Date\">", "PublishDate field name in Fields");
        success &= AssertContains(patchedXml, "<DataField>Release_Date</DataField>", "PublishDate datafield in Fields");
        success &= AssertContains(patchedXml, "=Fields!Release_Date.Value", "PublishDate field expression");
        success &= AssertContains(patchedXml, "<Column Name=\"Release_Date\"", "PublishDate column name in QueryDesignerState");
        success &= AssertContains(patchedXml, "<Value>Release Date</Value>", "PublishDate literal header textbox value");

        // Verify PageCount patches
        success &= AssertContains(patchedXml, "<Field Name=\"Number_of_Pages\">", "PageCount field name in Fields");
        success &= AssertContains(patchedXml, "<DataField>Number_of_Pages</DataField>", "PageCount datafield in Fields");
        success &= AssertContains(patchedXml, "=Fields!Number_of_Pages.Value", "PageCount field expression");
        success &= AssertContains(patchedXml, "<Column Name=\"Number_of_Pages\"", "PageCount column name in QueryDesignerState");
        success &= AssertContains(patchedXml, "<Value>Number of Pages</Value>", "PageCount literal header textbox value");

        // 2. Test second-time patch (subsequent patch on top of previously patched report XML)
        var secondRenames = new Dictionary<string, string>
        {
            { "Title", "Awesome Title" },
            { "PublishDate", "Date Published" },
            { "PageCount", "Pages Total" }
        };

        var previousMappings = new Dictionary<string, string>
        {
            { "Title", "Book Title" },
            { "PublishDate", "Release Date" },
            { "PageCount", "Number of Pages" }
        };

        string secondPatchedXml = RdlPatchService.ApplyRdlPatches(patchedXml, secondRenames, previousMappings);

        Console.WriteLine("\n--- Debug Info ---");
        // Print lines containing <Value> and the headers
        foreach (var line in secondPatchedXml.Split('\n'))
        {
            if (line.Contains("<Value>") && !line.Contains("Fields!"))
            {
                Console.WriteLine("Found Header Textbox Value: " + line.Trim());
            }
        }

        Console.WriteLine("\n--- Second-Time Patch Verification ---");
        // Verify Title patches
        success &= AssertContains(secondPatchedXml, "<Field Name=\"Awesome_Title\">", "Second Title field name in Fields");
        success &= AssertContains(secondPatchedXml, "<DataField>Awesome_Title</DataField>", "Second Title datafield in Fields");
        success &= AssertContains(secondPatchedXml, "=Fields!Awesome_Title.Value", "Second Title field expression");
        success &= AssertContains(secondPatchedXml, "<Column Name=\"Awesome_Title\"", "Second Title column name in QueryDesignerState");
        success &= AssertContains(secondPatchedXml, "<Value>Awesome Title</Value>", "Second Title literal header textbox value");

        // Verify PublishDate patches
        success &= AssertContains(secondPatchedXml, "<Field Name=\"Date_Published\">", "Second PublishDate field name in Fields");
        success &= AssertContains(secondPatchedXml, "<DataField>Date_Published</DataField>", "Second PublishDate datafield in Fields");
        success &= AssertContains(secondPatchedXml, "=Fields!Date_Published.Value", "Second PublishDate field expression");
        success &= AssertContains(secondPatchedXml, "<Column Name=\"Date_Published\"", "Second PublishDate column name in QueryDesignerState");
        success &= AssertContains(secondPatchedXml, "<Value>Date Published</Value>", "Second PublishDate literal header textbox value");

        // Verify PageCount patches
        success &= AssertContains(secondPatchedXml, "<Field Name=\"Pages_Total\">", "Second PageCount field name in Fields");
        success &= AssertContains(secondPatchedXml, "<DataField>Pages_Total</DataField>", "Second PageCount datafield in Fields");
        success &= AssertContains(secondPatchedXml, "=Fields!Pages_Total.Value", "Second PageCount field expression");
        success &= AssertContains(secondPatchedXml, "<Column Name=\"Pages_Total\"", "Second PageCount column name in QueryDesignerState");
        success &= AssertContains(secondPatchedXml, "<Value>Pages Total</Value>", "Second PageCount literal header textbox value");

        // Verify no duplicate fields or columns exist in first patched XML
        success &= AssertNotDuplicate(patchedXml, "<Field Name=\"Release_Date\">", "PublishDate field name in Fields");
        success &= AssertNotDuplicate(patchedXml, "<Field Name=\"Number_of_Pages\">", "PageCount field name in Fields");
        success &= AssertNotDuplicate(patchedXml, "<Column Name=\"Release_Date\"", "PublishDate column name in QueryDesignerState");
        success &= AssertNotDuplicate(patchedXml, "<Column Name=\"Number_of_Pages\"", "PageCount column name in QueryDesignerState");

        // Verify no duplicate fields or columns exist in second patched XML
        success &= AssertNotDuplicate(secondPatchedXml, "<Field Name=\"Date_Published\">", "Second PublishDate field name in Fields");
        success &= AssertNotDuplicate(secondPatchedXml, "<Field Name=\"Pages_Total\">", "Second PageCount field name in Fields");
        success &= AssertNotDuplicate(secondPatchedXml, "<Column Name=\"Date_Published\"", "Second PublishDate column name in QueryDesignerState");
        success &= AssertNotDuplicate(secondPatchedXml, "<Column Name=\"Pages_Total\"", "Second PageCount column name in QueryDesignerState");

        if (success)
        {
            Console.WriteLine("\nAll tests PASSED successfully!");
        }
        else
        {
            Console.WriteLine("\nSome tests FAILED!");
        }
    }

    static bool AssertContains(string content, string substring, string description)
    {
        if (content.Contains(substring))
        {
            Console.WriteLine($"[PASS] {description} found: '{substring}'");
            return true;
        }
        else
        {
            Console.WriteLine($"[FAIL] {description} NOT found: '{substring}'");
            return false;
        }
    }

    static bool AssertNotDuplicate(string content, string substring, string description)
    {
        int firstIdx = content.IndexOf(substring);
        if (firstIdx == -1)
        {
            Console.WriteLine($"[FAIL] {description} NOT found at all: '{substring}'");
            return false;
        }
        int secondIdx = content.IndexOf(substring, firstIdx + substring.Length);
        if (secondIdx == -1)
        {
            Console.WriteLine($"[PASS] {description} is unique (no duplicate): '{substring}'");
            return true;
        }
        else
        {
            Console.WriteLine($"[FAIL] {description} has DUPLICATES: '{substring}'");
            return false;
        }
    }
}
