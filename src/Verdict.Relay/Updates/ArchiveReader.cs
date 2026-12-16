using System.Formats.Tar;
using System.IO.Compression;

namespace Verdict.Relay.Updates;

/// <summary>Copies one entry, found by its exact name, out of a relay archive (<c>.tar.gz</c> or <c>.zip</c>, as
/// release.yml packs them). No other entry is read and no path from the archive is used: the target is given.</summary>
internal static class ArchiveReader
{
    /// <summary>Writes the regular-file entry <paramref name="entry"/> of the archive at <paramref name="archive"/> to
    /// <paramref name="target"/>. Throws <see cref="UpdateException"/> when the archive has no such entry, cannot be
    /// read, or the entry is over <paramref name="maxBytes"/>.</summary>
    public static void Extract(string archive, bool zip, string entry, string target, long maxBytes)
    {
        try
        {
            bool found = zip
                ? ExtractZip(archive, entry, target, maxBytes)
                : ExtractTarGz(archive, entry, target, maxBytes);
            if (!found)
            {
                throw new UpdateException(UpdateException.NoExecutable);
            }
        }
        catch (InvalidDataException exception)
        {
            throw new UpdateException(UpdateException.UnreadableArchive, exception);
        }
        catch (FormatException exception)
        {
            throw new UpdateException(UpdateException.UnreadableArchive, exception);
        }
        catch (EndOfStreamException exception)
        {
            throw new UpdateException(UpdateException.UnreadableArchive, exception);
        }
    }

    private static bool ExtractTarGz(string archive, string entry, string target, long maxBytes)
    {
        using FileStream file = File.OpenRead(archive);
        using GZipStream gzip = new(file, CompressionMode.Decompress);
        using TarReader reader = new(gzip);
        while (reader.GetNextEntry() is { } item)
        {
            bool regular = item.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
            if (regular && string.Equals(item.Name, entry, StringComparison.Ordinal))
            {
                if (item.Length > maxBytes || item.DataStream is null)
                {
                    throw new UpdateException(
                        item.DataStream is null ? UpdateException.NoExecutable : UpdateException.ArchiveTooLarge);
                }

                Copy(item.DataStream, target, maxBytes);
                return true;
            }
        }

        return false;
    }

    private static bool ExtractZip(string archive, string entry, string target, long maxBytes)
    {
        using ZipArchive zip = ZipFile.OpenRead(archive);
        foreach (ZipArchiveEntry item in zip.Entries)
        {
            // Some zip tools write a backslash between folder and file; the name is only compared.
            string name = item.FullName.Replace('\\', '/');
            if (string.Equals(name, entry, StringComparison.Ordinal))
            {
                if (item.Length > maxBytes)
                {
                    throw new UpdateException(UpdateException.ArchiveTooLarge);
                }

                using Stream data = item.Open();
                Copy(data, target, maxBytes);
                return true;
            }
        }

        return false;
    }

    private static void Copy(Stream data, string target, long maxBytes)
    {
        using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new UpdateException(UpdateException.ArchiveTooLarge);
            }

            output.Write(buffer, 0, read);
        }
    }
}
