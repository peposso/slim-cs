// QoiSharp (https://github.com/NUlliiON/QoiSharp, MIT, Copyright (c) 2021 Eugene Antonov): src/QoiSharp/*.cs concatenated unmodified
namespace QoiSharp.Codec
{
using System;

public enum Channels : byte
{
    /// <summary>
    /// 3-channel format containing data for Red, Green, Blue.
    /// </summary>
    Rgb = 3,
    
    /// <summary>
    /// 4-channel format containing data for Red, Green, Blue, and Alpha.
    /// </summary>
    RgbWithAlpha = 4
}

}
namespace QoiSharp.Codec
{
using System;

public enum ColorSpace : byte
{
    /// <summary>
    /// Gamma scaled RGB channels and a linear alpha channel.
    /// </summary>
    SRgb = 0,
    
    /// <summary>
    /// All channels are linear.
    /// </summary>
    Linear = 1
}

}
namespace QoiSharp.Codec
{
using System;

/// <summary>
/// QOI Codec.
/// </summary>
public static class QoiCodec
{
    public const byte Index = 0x00;
    public const byte Diff = 0x40;
    public const byte Luma = 0x80;
    public const byte Run = 0xC0;
    public const byte Rgb = 0xFE;
    public const byte Rgba = 0xFF;
    public const byte Mask2 = 0xC0;

    /// <summary>
    /// 2GB is the max file size that this implementation can safely handle. We guard
    /// against anything larger than that, assuming the worst case with 5 bytes per 
    /// pixel, rounded down to a nice clean value. 400 million pixels ought to be 
    /// enough for anybody.
    /// </summary>
    public static int MaxPixels = 400_000_000;
    
    public const int HashTableSize = 64; 
    
    public const byte HeaderSize = 14;
    public const string MagicString = "qoif";
    
    public static readonly int Magic = CalculateMagic(MagicString.AsSpan());
    public static readonly byte[] Padding = {0, 0, 0, 0, 0, 0, 0, 1};

    public static int CalculateHashTableIndex(int r, int g, int b, int a) =>
        ((r & 0xFF) * 3 + (g & 0xFF) * 5 + (b & 0xFF) * 7 + (a & 0xFF) * 11) % HashTableSize * 4;

    public static bool IsValidMagic(byte[] magic) => CalculateMagic(magic) == Magic;
    
    private static int CalculateMagic(ReadOnlySpan<char> chars) => chars[0] << 24 | chars[1] << 16 | chars[2] << 8 | chars[3];
    private static int CalculateMagic(ReadOnlySpan<byte> data) => data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3];
}

}
namespace QoiSharp.Exceptions
{
using System;

public class QoiDecodingException : Exception
{
    public QoiDecodingException(string message) : base(message)
    {
    }
}

}
namespace QoiSharp.Exceptions
{
using System;

public class QoiEncodingException : Exception
{
    public QoiEncodingException(string message) : base(message)
    {
    }
}


}
namespace QoiSharp
{
using System;
using QoiSharp.Codec;
using QoiSharp.Exceptions;

/// <summary>
/// QOI decoder.
/// </summary>
public static class QoiDecoder 
{
    /// <summary>
    /// Decodes QOI data into raw pixel data.
    /// </summary>
    /// <param name="data">QOI data</param>
    /// <returns>Decoding result.</returns>
    /// <exception cref="QoiDecodingException">Thrown when data is invalid.</exception>
    public static QoiImage Decode(byte[] data)
    {
        if (data.Length < QoiCodec.HeaderSize + QoiCodec.Padding.Length)
        {
            throw new QoiDecodingException("File too short");
        }
        
        if (!QoiCodec.IsValidMagic(data[..4]))
        {
            throw new QoiDecodingException("Invalid file magic"); // TODO: add magic value
        }

        int width = data[4] << 24 | data[5] << 16 | data[6] << 8 | data[7];
        int height = data[8] << 24 | data[9] << 16 | data[10] << 8 | data[11];
        byte channels = data[12]; 
        var colorSpace = (ColorSpace)data[13];

        if (width == 0)
        {
            throw new QoiDecodingException($"Invalid width: {width}");
        }
        if (height == 0 || height >= QoiCodec.MaxPixels / width)
        {
            throw new QoiDecodingException($"Invalid height: {height}. Maximum for this image is {QoiCodec.MaxPixels / width - 1}");
        }
        if (channels is not 3 and not 4)
        {
            throw new QoiDecodingException($"Invalid number of channels: {channels}");
        }
        
        byte[] index = new byte[QoiCodec.HashTableSize * 4];
        if (channels == 3) // TODO: delete
        {
            for (int indexPos = 3; indexPos < index.Length; indexPos += 4)
            {
                index[indexPos] = 255;
            }
        }

        byte[] pixels = new byte[width * height * channels];
        
        byte r = 0;
        byte g = 0;
        byte b = 0;
        byte a = 255;
        
        int run = 0;
        int p = QoiCodec.HeaderSize;

        for (int pxPos = 0; pxPos < pixels.Length; pxPos += channels)
        {
            if (run > 0)
            {
                run--;
            }
            else
            {
                byte b1 = data[p++];

                if (b1 == QoiCodec.Rgb)
                {
                    r = data[p++];
                    g = data[p++];
                    b = data[p++];
                }
                else if (b1 == QoiCodec.Rgba)
                {
                    r = data[p++];
                    g = data[p++];
                    b = data[p++];
                    a = data[p++];
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Index)
                {
                    int indexPos = (b1 & ~QoiCodec.Mask2) * 4;
                    r = index[indexPos];
                    g = index[indexPos + 1];
                    b = index[indexPos + 2];
                    a = index[indexPos + 3];
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Diff)
                {
                    r += (byte)(((b1 >> 4) & 0x03) - 2);
                    g += (byte)(((b1 >> 2) & 0x03) - 2);
                    b += (byte)((b1 & 0x03) - 2);
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Luma) 
                {
                    int b2 = data[p++];
                    int vg = (b1 & 0x3F) - 32;
                    r += (byte)(vg - 8 + ((b2 >> 4) & 0x0F));
                    g += (byte)vg;
                    b += (byte)(vg - 8 + (b2 & 0x0F));
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Run) 
                {
                    run = b1 & 0x3F;
                }
                
                int indexPos2 = QoiCodec.CalculateHashTableIndex(r, g, b, a);
                index[indexPos2] = r;
                index[indexPos2 + 1] = g;
                index[indexPos2 + 2] = b;
                index[indexPos2 + 3] = a;
            }

            pixels[pxPos] = r;
            pixels[pxPos + 1] = g;
            pixels[pxPos + 2] = b;
            if (channels == 4)
            {
                pixels[pxPos + 3] = a;
            }
        }
        
        int pixelsEnd = data.Length - QoiCodec.Padding.Length;
        for (int padIdx = 0; padIdx < QoiCodec.Padding.Length; padIdx++) 
        {
            if (data[pixelsEnd + padIdx] != QoiCodec.Padding[padIdx]) 
            {
                throw new InvalidOperationException("Invalid padding");
            }
        }

        return new QoiImage(pixels, width, height, (Channels)channels, colorSpace);
    }
}


}
namespace QoiSharp
{
using System;
using QoiSharp.Codec;
using QoiSharp.Exceptions;

/// <summary>
/// QOI encoder.
/// </summary>
public static class QoiEncoder
{
    /// <summary>
    /// Encodes raw pixel data into QOI.
    /// </summary>
    /// <param name="image">QOI image.</param>
    /// <returns>Encoded image.</returns>
    /// <exception cref="QoiEncodingException">Thrown when image information is invalid.</exception>
    public static byte[] Encode(QoiImage image)
    {
        if (image.Width == 0)
        {
            throw new QoiEncodingException($"Invalid width: {image.Width}");
        }

        if (image.Height == 0 || image.Height >= QoiCodec.MaxPixels / image.Width)
        {
            throw new QoiEncodingException($"Invalid height: {image.Height}. Maximum for this image is {QoiCodec.MaxPixels / image.Width - 1}");
        }

        int width = image.Width;
        int height = image.Height;
        byte channels = (byte)image.Channels;
        byte colorSpace = (byte)image.ColorSpace;
        byte[] pixels = image.Data;

        byte[] bytes = new byte[QoiCodec.HeaderSize + QoiCodec.Padding.Length + (width * height * channels)];

        bytes[0] = (byte)(QoiCodec.Magic >> 24);
        bytes[1] = (byte)(QoiCodec.Magic >> 16);
        bytes[2] = (byte)(QoiCodec.Magic >> 8);
        bytes[3] = (byte)QoiCodec.Magic;

        bytes[4] = (byte)(width >> 24);
        bytes[5] = (byte)(width >> 16);
        bytes[6] = (byte)(width >> 8);
        bytes[7] = (byte)width;

        bytes[8] = (byte)(height >> 24);
        bytes[9] = (byte)(height >> 16);
        bytes[10] = (byte)(height >> 8);
        bytes[11] = (byte)height;

        bytes[12] = channels;
        bytes[13] = colorSpace;

        byte[] index = new byte[QoiCodec.HashTableSize * 4];

        byte prevR = 0;
        byte prevG = 0;
        byte prevB = 0;
        byte prevA = 255;

        byte r = 0;
        byte g = 0;
        byte b = 0;
        byte a = 255;

        int run = 0;
        int p = QoiCodec.HeaderSize;
        bool hasAlpha = channels == 4;

        int pixelsLength = width * height * channels;
        int pixelsEnd = pixelsLength - channels;
        int counter = 0;

        for (int pxPos = 0; pxPos < pixelsLength; pxPos += channels)
        {
            r = pixels[pxPos];
            g = pixels[pxPos + 1];
            b = pixels[pxPos + 2];
            if (hasAlpha)
            {
                a = pixels[pxPos + 3];
            }

            if (RgbaEquals(prevR, prevG, prevB, prevA, r, g, b, a))
            {
                run++;
                if (run == 62 || pxPos == pixelsEnd)
                {
                    bytes[p++] = (byte)(QoiCodec.Run | (run - 1));
                    run = 0;
                }
            }
            else
            {
                if (run > 0)
                {
                    bytes[p++] = (byte)(QoiCodec.Run | (run - 1));
                    run = 0;
                }

                int indexPos = QoiCodec.CalculateHashTableIndex(r, g, b, a);

                if (RgbaEquals(r, g, b, a, index[indexPos], index[indexPos + 1], index[indexPos + 2], index[indexPos + 3]))
                {
                    bytes[p++] = (byte)(QoiCodec.Index | (indexPos / 4));
                }
                else
                {
                    index[indexPos] = r;
                    index[indexPos + 1] = g;
                    index[indexPos + 2] = b;
                    index[indexPos + 3] = a;

                    if (a == prevA)
                    {
                        int vr = r - prevR;
                        int vg = g - prevG;
                        int vb = b - prevB;

                        int vgr = vr - vg;
                        int vgb = vb - vg;

                        if (vr is > -3 and < 2 &&
                            vg is > -3 and < 2 &&
                            vb is > -3 and < 2)
                        {
                            counter++;
                            bytes[p++] = (byte)(QoiCodec.Diff | (vr + 2) << 4 | (vg + 2) << 2 | (vb + 2));
                        }
                        else if (vgr is > -9 and < 8 &&
                                 vg is > -33 and < 32 &&
                                 vgb is > -9 and < 8
                                )
                        {
                            bytes[p++] = (byte)(QoiCodec.Luma | (vg + 32));
                            bytes[p++] = (byte)((vgr + 8) << 4 | (vgb + 8));
                        }
                        else
                        {
                            bytes[p++] = QoiCodec.Rgb;
                            bytes[p++] = r;
                            bytes[p++] = g;
                            bytes[p++] = b;
                        }
                    }
                    else
                    {
                        bytes[p++] = QoiCodec.Rgba;
                        bytes[p++] = r;
                        bytes[p++] = g;
                        bytes[p++] = b;
                        bytes[p++] = a;
                    }
                }
            }

            prevR = r;
            prevG = g;
            prevB = b;
            prevA = a;
        }

        for (int padIdx = 0; padIdx < QoiCodec.Padding.Length; padIdx++)
        {
            bytes[p + padIdx] = QoiCodec.Padding[padIdx];
        }

        p += QoiCodec.Padding.Length;

        return bytes[..p];
    }

    private static bool RgbaEquals(byte r1, byte g1, byte b1, byte a1, byte r2, byte g2, byte b2, byte a2) =>
        r1 == r2 &&
        g1 == g2 &&
        b1 == b2 &&
        a1 == a2;
}


}
namespace QoiSharp
{
using System;
using QoiSharp.Codec;

/// <summary>
/// QOI image.
/// </summary>
public class QoiImage
{
    /// <summary>
    /// Raw pixel data.
    /// </summary>
    public byte[] Data { get; }
    
    /// <summary>
    /// Image width.
    /// </summary>
    public int Width { get; }
    
    /// <summary>
    /// Image height
    /// </summary>
    public int Height { get; }
    
    /// <summary>
    /// Channels.
    /// </summary>
    public Channels Channels { get; }
    
    /// <summary>
    /// Color space.
    /// </summary>
    public ColorSpace ColorSpace { get; }
    
    /// <summary>
    /// Default constructor.
    /// </summary>
    public QoiImage(byte[] data, int width, int height, Channels channels, ColorSpace colorSpace = ColorSpace.SRgb)
    {
        Data = data;
        Width = width;
        Height = height;
        Channels = channels;
        ColorSpace = colorSpace;
    }
}

}

// ---- generated by tools/gen_qoi_bench.py: do not edit ----
namespace SlimCs.Workloads
{
    /// <summary>QoiSharp: an n x n RGBA image encoded to QOI then decoded. Returns encoded length * 1000 + bad pixels + w + h.</summary>
    public static class QoiBench
    {
        public const string Script = @"// QoiSharp (https://github.com/NUlliiON/QoiSharp, MIT, Copyright (c) 2021 Eugene Antonov): src/QoiSharp/*.cs concatenated unmodified
namespace QoiSharp.Codec;

public enum Channels : byte
{
    /// <summary>
    /// 3-channel format containing data for Red, Green, Blue.
    /// </summary>
    Rgb = 3,
    
    /// <summary>
    /// 4-channel format containing data for Red, Green, Blue, and Alpha.
    /// </summary>
    RgbWithAlpha = 4
}

namespace QoiSharp.Codec;

public enum ColorSpace : byte
{
    /// <summary>
    /// Gamma scaled RGB channels and a linear alpha channel.
    /// </summary>
    SRgb = 0,
    
    /// <summary>
    /// All channels are linear.
    /// </summary>
    Linear = 1
}

namespace QoiSharp.Codec;

/// <summary>
/// QOI Codec.
/// </summary>
public static class QoiCodec
{
    public const byte Index = 0x00;
    public const byte Diff = 0x40;
    public const byte Luma = 0x80;
    public const byte Run = 0xC0;
    public const byte Rgb = 0xFE;
    public const byte Rgba = 0xFF;
    public const byte Mask2 = 0xC0;

    /// <summary>
    /// 2GB is the max file size that this implementation can safely handle. We guard
    /// against anything larger than that, assuming the worst case with 5 bytes per 
    /// pixel, rounded down to a nice clean value. 400 million pixels ought to be 
    /// enough for anybody.
    /// </summary>
    public static int MaxPixels = 400_000_000;
    
    public const int HashTableSize = 64; 
    
    public const byte HeaderSize = 14;
    public const string MagicString = ""qoif"";
    
    public static readonly int Magic = CalculateMagic(MagicString.AsSpan());
    public static readonly byte[] Padding = {0, 0, 0, 0, 0, 0, 0, 1};

    public static int CalculateHashTableIndex(int r, int g, int b, int a) =>
        ((r & 0xFF) * 3 + (g & 0xFF) * 5 + (b & 0xFF) * 7 + (a & 0xFF) * 11) % HashTableSize * 4;

    public static bool IsValidMagic(byte[] magic) => CalculateMagic(magic) == Magic;
    
    private static int CalculateMagic(ReadOnlySpan<char> chars) => chars[0] << 24 | chars[1] << 16 | chars[2] << 8 | chars[3];
    private static int CalculateMagic(ReadOnlySpan<byte> data) => data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3];
}

namespace QoiSharp.Exceptions;

public class QoiDecodingException : Exception
{
    public QoiDecodingException(string message) : base(message)
    {
    }
}

namespace QoiSharp.Exceptions;

public class QoiEncodingException : Exception
{
    public QoiEncodingException(string message) : base(message)
    {
    }
}

using QoiSharp.Codec;
using QoiSharp.Exceptions;

namespace QoiSharp;

/// <summary>
/// QOI decoder.
/// </summary>
public static class QoiDecoder 
{
    /// <summary>
    /// Decodes QOI data into raw pixel data.
    /// </summary>
    /// <param name=""data"">QOI data</param>
    /// <returns>Decoding result.</returns>
    /// <exception cref=""QoiDecodingException"">Thrown when data is invalid.</exception>
    public static QoiImage Decode(byte[] data)
    {
        if (data.Length < QoiCodec.HeaderSize + QoiCodec.Padding.Length)
        {
            throw new QoiDecodingException(""File too short"");
        }
        
        if (!QoiCodec.IsValidMagic(data[..4]))
        {
            throw new QoiDecodingException(""Invalid file magic""); // TODO: add magic value
        }

        int width = data[4] << 24 | data[5] << 16 | data[6] << 8 | data[7];
        int height = data[8] << 24 | data[9] << 16 | data[10] << 8 | data[11];
        byte channels = data[12]; 
        var colorSpace = (ColorSpace)data[13];

        if (width == 0)
        {
            throw new QoiDecodingException($""Invalid width: {width}"");
        }
        if (height == 0 || height >= QoiCodec.MaxPixels / width)
        {
            throw new QoiDecodingException($""Invalid height: {height}. Maximum for this image is {QoiCodec.MaxPixels / width - 1}"");
        }
        if (channels is not 3 and not 4)
        {
            throw new QoiDecodingException($""Invalid number of channels: {channels}"");
        }
        
        byte[] index = new byte[QoiCodec.HashTableSize * 4];
        if (channels == 3) // TODO: delete
        {
            for (int indexPos = 3; indexPos < index.Length; indexPos += 4)
            {
                index[indexPos] = 255;
            }
        }

        byte[] pixels = new byte[width * height * channels];
        
        byte r = 0;
        byte g = 0;
        byte b = 0;
        byte a = 255;
        
        int run = 0;
        int p = QoiCodec.HeaderSize;

        for (int pxPos = 0; pxPos < pixels.Length; pxPos += channels)
        {
            if (run > 0)
            {
                run--;
            }
            else
            {
                byte b1 = data[p++];

                if (b1 == QoiCodec.Rgb)
                {
                    r = data[p++];
                    g = data[p++];
                    b = data[p++];
                }
                else if (b1 == QoiCodec.Rgba)
                {
                    r = data[p++];
                    g = data[p++];
                    b = data[p++];
                    a = data[p++];
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Index)
                {
                    int indexPos = (b1 & ~QoiCodec.Mask2) * 4;
                    r = index[indexPos];
                    g = index[indexPos + 1];
                    b = index[indexPos + 2];
                    a = index[indexPos + 3];
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Diff)
                {
                    r += (byte)(((b1 >> 4) & 0x03) - 2);
                    g += (byte)(((b1 >> 2) & 0x03) - 2);
                    b += (byte)((b1 & 0x03) - 2);
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Luma) 
                {
                    int b2 = data[p++];
                    int vg = (b1 & 0x3F) - 32;
                    r += (byte)(vg - 8 + ((b2 >> 4) & 0x0F));
                    g += (byte)vg;
                    b += (byte)(vg - 8 + (b2 & 0x0F));
                }
                else if ((b1 & QoiCodec.Mask2) == QoiCodec.Run) 
                {
                    run = b1 & 0x3F;
                }
                
                int indexPos2 = QoiCodec.CalculateHashTableIndex(r, g, b, a);
                index[indexPos2] = r;
                index[indexPos2 + 1] = g;
                index[indexPos2 + 2] = b;
                index[indexPos2 + 3] = a;
            }

            pixels[pxPos] = r;
            pixels[pxPos + 1] = g;
            pixels[pxPos + 2] = b;
            if (channels == 4)
            {
                pixels[pxPos + 3] = a;
            }
        }
        
        int pixelsEnd = data.Length - QoiCodec.Padding.Length;
        for (int padIdx = 0; padIdx < QoiCodec.Padding.Length; padIdx++) 
        {
            if (data[pixelsEnd + padIdx] != QoiCodec.Padding[padIdx]) 
            {
                throw new InvalidOperationException(""Invalid padding"");
            }
        }

        return new QoiImage(pixels, width, height, (Channels)channels, colorSpace);
    }
}

using QoiSharp.Codec;
using QoiSharp.Exceptions;

namespace QoiSharp;

/// <summary>
/// QOI encoder.
/// </summary>
public static class QoiEncoder
{
    /// <summary>
    /// Encodes raw pixel data into QOI.
    /// </summary>
    /// <param name=""image"">QOI image.</param>
    /// <returns>Encoded image.</returns>
    /// <exception cref=""QoiEncodingException"">Thrown when image information is invalid.</exception>
    public static byte[] Encode(QoiImage image)
    {
        if (image.Width == 0)
        {
            throw new QoiEncodingException($""Invalid width: {image.Width}"");
        }

        if (image.Height == 0 || image.Height >= QoiCodec.MaxPixels / image.Width)
        {
            throw new QoiEncodingException($""Invalid height: {image.Height}. Maximum for this image is {QoiCodec.MaxPixels / image.Width - 1}"");
        }

        int width = image.Width;
        int height = image.Height;
        byte channels = (byte)image.Channels;
        byte colorSpace = (byte)image.ColorSpace;
        byte[] pixels = image.Data;

        byte[] bytes = new byte[QoiCodec.HeaderSize + QoiCodec.Padding.Length + (width * height * channels)];

        bytes[0] = (byte)(QoiCodec.Magic >> 24);
        bytes[1] = (byte)(QoiCodec.Magic >> 16);
        bytes[2] = (byte)(QoiCodec.Magic >> 8);
        bytes[3] = (byte)QoiCodec.Magic;

        bytes[4] = (byte)(width >> 24);
        bytes[5] = (byte)(width >> 16);
        bytes[6] = (byte)(width >> 8);
        bytes[7] = (byte)width;

        bytes[8] = (byte)(height >> 24);
        bytes[9] = (byte)(height >> 16);
        bytes[10] = (byte)(height >> 8);
        bytes[11] = (byte)height;

        bytes[12] = channels;
        bytes[13] = colorSpace;

        byte[] index = new byte[QoiCodec.HashTableSize * 4];

        byte prevR = 0;
        byte prevG = 0;
        byte prevB = 0;
        byte prevA = 255;

        byte r = 0;
        byte g = 0;
        byte b = 0;
        byte a = 255;

        int run = 0;
        int p = QoiCodec.HeaderSize;
        bool hasAlpha = channels == 4;

        int pixelsLength = width * height * channels;
        int pixelsEnd = pixelsLength - channels;
        int counter = 0;

        for (int pxPos = 0; pxPos < pixelsLength; pxPos += channels)
        {
            r = pixels[pxPos];
            g = pixels[pxPos + 1];
            b = pixels[pxPos + 2];
            if (hasAlpha)
            {
                a = pixels[pxPos + 3];
            }

            if (RgbaEquals(prevR, prevG, prevB, prevA, r, g, b, a))
            {
                run++;
                if (run == 62 || pxPos == pixelsEnd)
                {
                    bytes[p++] = (byte)(QoiCodec.Run | (run - 1));
                    run = 0;
                }
            }
            else
            {
                if (run > 0)
                {
                    bytes[p++] = (byte)(QoiCodec.Run | (run - 1));
                    run = 0;
                }

                int indexPos = QoiCodec.CalculateHashTableIndex(r, g, b, a);

                if (RgbaEquals(r, g, b, a, index[indexPos], index[indexPos + 1], index[indexPos + 2], index[indexPos + 3]))
                {
                    bytes[p++] = (byte)(QoiCodec.Index | (indexPos / 4));
                }
                else
                {
                    index[indexPos] = r;
                    index[indexPos + 1] = g;
                    index[indexPos + 2] = b;
                    index[indexPos + 3] = a;

                    if (a == prevA)
                    {
                        int vr = r - prevR;
                        int vg = g - prevG;
                        int vb = b - prevB;

                        int vgr = vr - vg;
                        int vgb = vb - vg;

                        if (vr is > -3 and < 2 &&
                            vg is > -3 and < 2 &&
                            vb is > -3 and < 2)
                        {
                            counter++;
                            bytes[p++] = (byte)(QoiCodec.Diff | (vr + 2) << 4 | (vg + 2) << 2 | (vb + 2));
                        }
                        else if (vgr is > -9 and < 8 &&
                                 vg is > -33 and < 32 &&
                                 vgb is > -9 and < 8
                                )
                        {
                            bytes[p++] = (byte)(QoiCodec.Luma | (vg + 32));
                            bytes[p++] = (byte)((vgr + 8) << 4 | (vgb + 8));
                        }
                        else
                        {
                            bytes[p++] = QoiCodec.Rgb;
                            bytes[p++] = r;
                            bytes[p++] = g;
                            bytes[p++] = b;
                        }
                    }
                    else
                    {
                        bytes[p++] = QoiCodec.Rgba;
                        bytes[p++] = r;
                        bytes[p++] = g;
                        bytes[p++] = b;
                        bytes[p++] = a;
                    }
                }
            }

            prevR = r;
            prevG = g;
            prevB = b;
            prevA = a;
        }

        for (int padIdx = 0; padIdx < QoiCodec.Padding.Length; padIdx++)
        {
            bytes[p + padIdx] = QoiCodec.Padding[padIdx];
        }

        p += QoiCodec.Padding.Length;

        return bytes[..p];
    }

    private static bool RgbaEquals(byte r1, byte g1, byte b1, byte a1, byte r2, byte g2, byte b2, byte a2) =>
        r1 == r2 &&
        g1 == g2 &&
        b1 == b2 &&
        a1 == a2;
}

using QoiSharp.Codec;

namespace QoiSharp;

/// <summary>
/// QOI image.
/// </summary>
public class QoiImage
{
    /// <summary>
    /// Raw pixel data.
    /// </summary>
    public byte[] Data { get; }
    
    /// <summary>
    /// Image width.
    /// </summary>
    public int Width { get; }
    
    /// <summary>
    /// Image height
    /// </summary>
    public int Height { get; }
    
    /// <summary>
    /// Channels.
    /// </summary>
    public Channels Channels { get; }
    
    /// <summary>
    /// Color space.
    /// </summary>
    public ColorSpace ColorSpace { get; }
    
    /// <summary>
    /// Default constructor.
    /// </summary>
    public QoiImage(byte[] data, int width, int height, Channels channels, ColorSpace colorSpace = ColorSpace.SRgb)
    {
        Data = data;
        Width = width;
        Height = height;
        Channels = channels;
        ColorSpace = colorSpace;
    }
}

var px = new byte[n * n * 4];
for (int y = 0; y < n; y++)
    for (int x = 0; x < n; x++)
    {
        int i = (y * n + x) * 4;
        bool flat = ((x >> 4) + (y >> 4)) % 3 == 0;
        px[i] = flat ? (byte)10 : (byte)x;
        px[i + 1] = flat ? (byte)20 : (byte)(y + (x & 3));
        px[i + 2] = flat ? (byte)30 : (byte)(x ^ y);
        px[i + 3] = x < n / 2 ? (byte)255 : (byte)(200 + (y & 7));
    }
var enc = QoiSharp.QoiEncoder.Encode(new QoiSharp.QoiImage(px, n, n, QoiSharp.Codec.Channels.RgbWithAlpha));
var dec = QoiSharp.QoiDecoder.Decode(enc);
long bad = 0;
for (int i = 0; i < px.Length; i++) if (dec.Data[i] != px[i]) bad++;
return enc.Length * 1000L + bad + dec.Width + dec.Height;
";

        public static long Native(int n)
        {
            var px = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = (y * n + x) * 4;
                    bool flat = ((x >> 4) + (y >> 4)) % 3 == 0;
                    px[i] = flat ? (byte)10 : (byte)x;
                    px[i + 1] = flat ? (byte)20 : (byte)(y + (x & 3));
                    px[i + 2] = flat ? (byte)30 : (byte)(x ^ y);
                    px[i + 3] = x < n / 2 ? (byte)255 : (byte)(200 + (y & 7));
                }
            var enc = QoiSharp.QoiEncoder.Encode(new QoiSharp.QoiImage(px, n, n, QoiSharp.Codec.Channels.RgbWithAlpha));
            var dec = QoiSharp.QoiDecoder.Decode(enc);
            long bad = 0;
            for (int i = 0; i < px.Length; i++) if (dec.Data[i] != px[i]) bad++;
            return enc.Length * 1000L + bad + dec.Width + dec.Height;
        }
    }
}
