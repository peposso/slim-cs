using StbImageSharp.Decoding;
using StbImageSharp.Utility;
using System.IO;
using System.Runtime.InteropServices;
using System;
namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class AnimatedFrameResult : ImageResult
	{
		public int Delay
		{
			get; set;
		}
	}
}



namespace StbImageSharp.Utility
{
	internal static class ArrayExtensions
	{
		public static void Clear(this Array array)
		{
			Array.Clear(array, 0, array.Length);
		}

		public static void Set<T>(this T[] array, int index, int length, T value)
		{
			for(var i = index; i < index + length; ++i)
			{
				array[i] = value;
			}
		}

		public static void Set<T>(this T[] array, T value)
		{
			array.Set(0, array.Length, value);
		}

		public static void memcpy<T>(this T[] a, FakePtr<T> b, int count) where T: new()
		{
			Array.Copy(b._array, b.Offset, a, 0, count);
		}
	}
}






namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class BmpDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct stbi__bmp_data
		{
			public int bpp;
			public int offset;
			public int hsz;
			public uint mr;
			public uint mg;
			public uint mb;
			public uint ma;
			public uint all_a;
		}

		private static readonly uint[] mul_table = { 0, 0xff, 0x55, 0x49, 0x11, 0x21, 0x41, 0x81, 0x01 };
		private static readonly uint[] shift_table = { 0, 0, 0, 1, 0, 2, 4, 6, 0 };

		private BmpDecoder(Stream stream) : base(stream)
		{
		}

		private static int stbi__high_bit(uint z)
		{
			var n = 0;
			if (z == 0)
				return -1;
			if (z >= 0x10000)
			{
				n += 16;
				z >>= 16;
			}

			if (z >= 0x00100)
			{
				n += 8;
				z >>= 8;
			}

			if (z >= 0x00010)
			{
				n += 4;
				z >>= 4;
			}

			if (z >= 0x00004)
			{
				n += 2;
				z >>= 2;
			}

			if (z >= 0x00002)
			{
				n += 1;
				z >>= 1;
			}

			return n;
		}

		private static int stbi__bitcount(uint a)
		{
			a = (a & 0x55555555) + ((a >> 1) & 0x55555555);
			a = (a & 0x33333333) + ((a >> 2) & 0x33333333);
			a = (a + (a >> 4)) & 0x0f0f0f0f;
			a = a + (a >> 8);
			a = a + (a >> 16);
			return (int)(a & 0xff);
		}

		private static int stbi__shiftsigned(uint v, int shift, int bits)
		{
			if (shift < 0)
				v <<= -shift;
			else
				v >>= shift;
			v >>= 8 - bits;
			return (int)(v * (int)mul_table[bits]) >> (int)shift_table[bits];
		}

		private void stbi__bmp_parse_header(ref stbi__bmp_data info)
		{
			var hsz = 0;
			if (stbi__get8() != 'B' || stbi__get8() != 'M')
				stbi__err("not BMP");
			stbi__get32le();
			stbi__get16le();
			stbi__get16le();
			info.offset = (int)stbi__get32le();
			info.hsz = hsz = (int)stbi__get32le();
			info.mr = info.mg = info.mb = info.ma = 0;
			if (hsz != 12 && hsz != 40 && hsz != 56 && hsz != 108 && hsz != 124)
				stbi__err("unknown BMP");
			if (hsz == 12)
			{
				img_x = stbi__get16le();
				img_y = stbi__get16le();
			}
			else
			{
				img_x = (int)stbi__get32le();
				img_y = (int)stbi__get32le();
			}

			if (stbi__get16le() != 1)
				stbi__err("bad BMP");
			info.bpp = stbi__get16le();
			if (hsz != 12)
			{
				var compress = (int)stbi__get32le();
				if (compress == 1 || compress == 2)
					stbi__err("BMP RLE");
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				if (hsz == 40 || hsz == 56)
				{
					if (hsz == 56)
					{
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
					}

					if (info.bpp == 16 || info.bpp == 32)
					{
						if (compress == 0)
						{
							if (info.bpp == 32)
							{
								info.mr = 0xffu << 16;
								info.mg = 0xffu << 8;
								info.mb = 0xffu << 0;
								info.ma = 0xffu << 24;
								info.all_a = 0;
							}
							else
							{
								info.mr = 31u << 10;
								info.mg = 31u << 5;
								info.mb = 31u << 0;
							}
						}
						else if (compress == 3)
						{
							info.mr = stbi__get32le();
							info.mg = stbi__get32le();
							info.mb = stbi__get32le();
							if (info.mr == info.mg && info.mg == info.mb) stbi__err("bad BMP");
						}
						else
						{
							stbi__err("bad BMP");
						}
					}
				}
				else
				{
					var i = 0;
					if (hsz != 108 && hsz != 124)
						stbi__err("bad BMP");
					info.mr = stbi__get32le();
					info.mg = stbi__get32le();
					info.mb = stbi__get32le();
					info.ma = stbi__get32le();
					stbi__get32le();
					for (i = 0; i < 12; ++i) stbi__get32le();
					if (hsz == 124)
					{
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
					}
				}
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			byte[] _out_;
			var mr = (uint)0;
			var mg = (uint)0;
			var mb = (uint)0;
			var ma = (uint)0;
			uint all_a = 0;
			var pal = new byte[256 * 4];
			var psize = 0;
			var i = 0;
			var j = 0;
			var width = 0;
			var flip_vertically = 0;
			var pad = 0;
			var target = 0;
			var info = new stbi__bmp_data();
			info.all_a = 255;
			stbi__bmp_parse_header(ref info);
			flip_vertically = img_y > 0 ? 1 : 0;
			img_y = Math.Abs(img_y);
			mr = info.mr;
			mg = info.mg;
			mb = info.mb;
			ma = info.ma;
			all_a = info.all_a;
			if (info.hsz == 12)
			{
				if (info.bpp < 24)
					psize = (info.offset - 14 - 24) / 3;
			}
			else
			{
				if (info.bpp < 16)
					psize = (info.offset - 14 - info.hsz) >> 2;
			}

			img_n = ma != 0 ? 4 : 3;
			if (requiredComponents != null && (int)requiredComponents.Value >= 3)
				target = (int)requiredComponents.Value;
			else
				target = img_n;
			_out_ = new byte[target * img_x * img_y];
			if (info.bpp < 16)
			{
				var z = 0;
				if (psize == 0 || psize > 256) stbi__err("invalid");
				for (i = 0; i < psize; ++i)
				{
					pal[i * 4 + 2] = stbi__get8();
					pal[i * 4 + 1] = stbi__get8();
					pal[i * 4 + 0] = stbi__get8();
					if (info.hsz != 12)
						stbi__get8();
					pal[i * 4 + 3] = 255;
				}

				stbi__skip(info.offset - 14 - info.hsz - psize * (info.hsz == 12 ? 3 : 4));
				if (info.bpp == 1)
					width = (img_x + 7) >> 3;
				else if (info.bpp == 4)
					width = (img_x + 1) >> 1;
				else if (info.bpp == 8)
					width = img_x;
				else
					stbi__err("bad bpp");
				pad = -width & 3;
				if (info.bpp == 1)
					for (j = 0; j < img_y; ++j)
					{
						var bit_offset = 7;
						var v = (int)stbi__get8();
						for (i = 0; i < img_x; ++i)
						{
							var color = (v >> bit_offset) & 0x1;
							_out_[z++] = pal[color * 4 + 0];
							_out_[z++] = pal[color * 4 + 1];
							_out_[z++] = pal[color * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
							if (i + 1 == img_x)
								break;
							if (--bit_offset < 0)
							{
								bit_offset = 7;
								v = stbi__get8();
							}
						}

						stbi__skip(pad);
					}
				else
					for (j = 0; j < img_y; ++j)
					{
						for (i = 0; i < img_x; i += 2)
						{
							var v = (int)stbi__get8();
							var v2 = 0;
							if (info.bpp == 4)
							{
								v2 = v & 15;
								v >>= 4;
							}

							_out_[z++] = pal[v * 4 + 0];
							_out_[z++] = pal[v * 4 + 1];
							_out_[z++] = pal[v * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
							if (i + 1 == img_x)
								break;
							v = info.bpp == 8 ? stbi__get8() : v2;
							_out_[z++] = pal[v * 4 + 0];
							_out_[z++] = pal[v * 4 + 1];
							_out_[z++] = pal[v * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
						}

						stbi__skip(pad);
					}
			}
			else
			{
				var rshift = 0;
				var gshift = 0;
				var bshift = 0;
				var ashift = 0;
				var rcount = 0;
				var gcount = 0;
				var bcount = 0;
				var acount = 0;
				var z = 0;
				var easy = 0;
				stbi__skip(info.offset - 14 - info.hsz);
				if (info.bpp == 24)
					width = 3 * img_x;
				else if (info.bpp == 16)
					width = 2 * img_x;
				else
					width = 0;
				pad = -width & 3;
				if (info.bpp == 24)
					easy = 1;
				else if (info.bpp == 32)
					if (mb == 0xff && mg == 0xff00 && mr == 0x00ff0000 && ma == 0xff000000)
						easy = 2;
				if (easy == 0)
				{
					if (mr == 0 || mg == 0 || mb == 0) stbi__err("bad masks");
					rshift = stbi__high_bit(mr) - 7;
					rcount = stbi__bitcount(mr);
					gshift = stbi__high_bit(mg) - 7;
					gcount = stbi__bitcount(mg);
					bshift = stbi__high_bit(mb) - 7;
					bcount = stbi__bitcount(mb);
					ashift = stbi__high_bit(ma) - 7;
					acount = stbi__bitcount(ma);
				}

				for (j = 0; j < img_y; ++j)
				{
					if (easy != 0)
					{
						for (i = 0; i < img_x; ++i)
						{
							byte a = 0;
							_out_[z + 2] = stbi__get8();
							_out_[z + 1] = stbi__get8();
							_out_[z + 0] = stbi__get8();
							z += 3;
							a = (byte)(easy == 2 ? stbi__get8() : 255);
							all_a |= a;
							if (target == 4)
								_out_[z++] = a;
						}
					}
					else
					{
						var bpp = info.bpp;
						for (i = 0; i < img_x; ++i)
						{
							var v = bpp == 16 ? (uint)stbi__get16le() : stbi__get32le();
							uint a = 0;
							_out_[z++] = (byte)(stbi__shiftsigned(v & mr, rshift, rcount) & 255);
							_out_[z++] = (byte)(stbi__shiftsigned(v & mg, gshift, gcount) & 255);
							_out_[z++] = (byte)(stbi__shiftsigned(v & mb, bshift, bcount) & 255);
							a = (uint)(ma != 0 ? stbi__shiftsigned(v & ma, ashift, acount) : 255);
							all_a |= a;
							if (target == 4)
								_out_[z++] = (byte)(a & 255);
						}
					}

					stbi__skip(pad);
				}
			}

			if (target == 4 && all_a == 0)
				for (i = 4 * img_x * img_y - 1; i >= 0; i -= 4)
					_out_[i] = 255;
			if (flip_vertically != 0)
			{
				byte t = 0;
				var ptr = new FakePtr<byte>(_out_);
				for (j = 0; j < img_y >> 1; ++j)
				{
					var p1 = ptr + j * img_x * target;
					var p2 = ptr + (img_y - 1 - j) * img_x * target;
					for (i = 0; i < img_x * target; ++i)
					{
						t = p1[i];
						p1[i] = p2[i];
						p2[i] = t;
					}
				}
			}

			if (requiredComponents != null && (int)requiredComponents.Value != target)
				_out_ = Conversion.stbi__convert_format(_out_, target, (int)requiredComponents.Value, (uint)img_x,
					(uint)img_y);

			return new ImageResult
			{
				Width = img_x,
				Height = img_y,
				SourceComponents = (ColorComponents)img_n,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)img_n,
				BitsPerChannel = 8,
				Data = _out_
			};
		}

		private static bool TestInternal(Stream stream)
		{
			var sz = 0;
			if (stream.ReadByte() != 'B')
				return false;
			if (stream.ReadByte() != 'M')
				return false;

			stream.stbi__get32le();
			stream.stbi__get16le();
			stream.stbi__get16le();
			stream.stbi__get32le();
			sz = (int)stream.stbi__get32le();
			var r = sz == 12 || sz == 40 || sz == 56 || sz == 108 || sz == 124;
			return r;
		}

		public static bool Test(Stream stream)
		{
			var r = TestInternal(stream);
			stream.Rewind();
			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var info = new stbi__bmp_data
			{
				all_a = 255
			};

			var decoder = new BmpDecoder(stream);
			try
			{
				decoder.stbi__bmp_parse_header(ref info);
			}
			catch (Exception)
			{
				return null;
			}
			finally
			{
				stream.Rewind();
			}

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = info.ma != 0 ? ColorComponents.RedGreenBlueAlpha : ColorComponents.RedGreenBlue,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new BmpDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	enum ColorComponents
	{
		Grey = 1,
		GreyAlpha = 2,
		RedGreenBlue = 3,
		RedGreenBlueAlpha = 4
	}
}





namespace StbImageSharp
{
	internal static class Conversion
	{
		public static byte stbi__compute_y(int r, int g, int b)
		{
			return (byte)(((r * 77) + (g * 150) + (29 * b)) >> 8);
		}

		public static ushort stbi__compute_y_16(int r, int g, int b)
		{
			return (ushort)(((r * 77) + (g * 150) + (29 * b)) >> 8);
		}

		public static byte[] stbi__convert_format16(byte[] data, int img_n, int req_comp, uint x, uint y)
		{
			throw new NotImplementedException();
/*			int i = 0;
			int j = 0;
			if ((req_comp) == (img_n))
				return data;

			var good = new byte[req_comp * x * y * 2];
			FakePtr<byte> dataPtr = new FakePtr<byte>(data);
			FakePtr<byte> goodPtr = new FakePtr<byte>(good);
			for (j = (int)(0); (j) < ((int)(y)); ++j)
			{
				ushort* src = (ushort*)dataPtr + j * x * img_n;
				ushort* dest = (ushort*)goodPtr + j * x * req_comp;
				switch (((img_n) * 8 + (req_comp)))
				{
					case ((1) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 2)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(0xffff);
						}
						break;
					case ((1) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 3)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
						}
						break;
					case ((1) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 4)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
							dest[3] = (ushort)(0xffff);
						}
						break;
					case ((2) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 1)
						{
							dest[0] = (ushort)(src[0]);
						}
						break;
					case ((2) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 3)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
						}
						break;
					case ((2) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 4)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
							dest[3] = (ushort)(src[1]);
						}
						break;
					case ((3) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 4)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(src[1]);
							dest[2] = (ushort)(src[2]);
							dest[3] = (ushort)(0xffff);
						}
						break;
					case ((3) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 1)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((3) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 2)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (ushort)(0xffff);
						}
						break;
					case ((4) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 1)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((4) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 2)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (ushort)(src[3]);
						}
						break;
					case ((4) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 3)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(src[1]);
							dest[2] = (ushort)(src[2]);
						}
						break;
					default:
						Decoder.stbi__err("0");
						break;
				}
			}

			return good;*/
		}

		public static byte[] stbi__convert_format(byte[] data, int img_n, int req_comp, uint x, uint y)
		{
			int i = 0;
			int j = 0;
			if ((req_comp) == (img_n))
				return data;

			var good = new byte[req_comp * x * y];
			for (j = (int)(0); (j) < ((int)(y)); ++j)
			{
				FakePtr<byte> src = new FakePtr<byte>(data, (int)(j * x * img_n));
				FakePtr<byte> dest = new FakePtr<byte>(good, (int)(j * x * req_comp));
				switch (((img_n) * 8 + (req_comp)))
				{
					case ((1) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 2)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(255);
						}
						break;
					case ((1) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 3)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
						}
						break;
					case ((1) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 4)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
							dest[3] = (byte)(255);
						}
						break;
					case ((2) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 1)
						{
							dest[0] = (byte)(src[0]);
						}
						break;
					case ((2) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 3)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
						}
						break;
					case ((2) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 4)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
							dest[3] = (byte)(src[1]);
						}
						break;
					case ((3) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 4)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(src[1]);
							dest[2] = (byte)(src[2]);
							dest[3] = (byte)(255);
						}
						break;
					case ((3) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 1)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((3) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 2)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (byte)(255);
						}
						break;
					case ((4) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 1)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((4) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 2)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (byte)(src[3]);
						}
						break;
					case ((4) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 3)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(src[1]);
							dest[2] = (byte)(src[2]);
						}
						break;
					default:
						Decoder.stbi__err("0");
						break;
				}
			}

			return good;
		}

		public static byte[] stbi__convert_16_to_8(byte[] orig, int w, int h, int channels)
		{
			throw new NotImplementedException();

/*			int i = 0;
			int img_len = (int)(w * h * channels);
			var reduced = new byte[img_len];

			fixed (byte* ptr2 = &orig[0])
			{
				ushort* ptr = (ushort*)ptr2;
				for (i = (int)(0); (i) < (img_len); ++i)
				{
					reduced[i] = ((byte)((ptr[i] >> 8) & 0xFF));
				}
			}
			return reduced;*/
		}

		public static ushort[] stbi__convert_8_to_16(byte[] orig, int w, int h, int channels)
		{
			int i = 0;
			int img_len = (int)(w * h * channels);
			var enlarged = new ushort[img_len];
			for (i = (int)(0); (i) < (img_len); ++i)
			{
				enlarged[i] = ((ushort)((orig[i] << 8) + orig[i]));
			}

			return enlarged;
		}

		public static void stbi__vertical_flip(byte[] image, int w, int h, int bytes_per_pixel)
		{
			int row = 0;
			int bytes_per_row = w * bytes_per_pixel;
			byte[] temp = new byte[2048];
			for (row = (int)(0); (row) < (h >> 1); row++)
			{
				FakePtr<byte> row0 = new FakePtr<byte>(image, (int)(row * bytes_per_row));
				FakePtr<byte> row1 = new FakePtr<byte>(image, (int)((h - row - 1) * bytes_per_row));
				int bytes_left = bytes_per_row;
				while ((bytes_left) != 0)
				{
					int bytes_copy = (((bytes_left) < (2048)) ? bytes_left : 2048);
					temp.memcpy(row0, bytes_copy);
					row0.memcpy(row1, bytes_copy);
					row1.memcpy(temp, bytes_copy);
					row0 += bytes_copy;
					row1 += bytes_copy;
					bytes_left -= bytes_copy;
				}
			}
		}
	}
}





namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class Decoder
	{
		public const int STBI__SCAN_load = 0;
		public const int STBI__SCAN_type = 1;
		public const int STBI__SCAN_header = 2;
		protected int img_x = 0;
		protected int img_y = 0;
		protected int img_n = 0;

		public Stream Stream { get; private set; }

		protected Decoder(Stream stream)
		{
			Stream = stream ?? throw new ArgumentNullException(nameof(stream));
		}

		protected uint stbi__get32be()
		{
			return Stream.stbi__get32be();
		}

		protected int stbi__get16be()
		{
			return Stream.stbi__get16be();
		}

		protected uint stbi__get32le()
		{
			return Stream.stbi__get32le();
		}

		protected int stbi__get16le()
		{
			return Stream.stbi__get16le();
		}

		protected byte stbi__get8()
		{
			return Stream.stbi__get8();
		}

		protected bool stbi__getn(byte[] buffer, int offset, int count)
		{
			var read = Stream.Read(buffer, offset, count);

			return read == count;
		}

		protected void stbi__skip(int count)
		{
			Stream.stbi__skip(count);
		}

		protected bool stbi__at_eof()
		{
			return Stream.Position == Stream.Length;
		}

		internal static void stbi__err(string message)
		{
			throw new Exception(message);
		}
	}
}



namespace StbImageSharp.Utility
{
	internal struct FakePtr<T> where T: new()
	{
		public static FakePtr<T> Null = new FakePtr<T>(null);

		public readonly T[] _array;

		public int Offset;

		public bool IsNull
		{
			get
			{
				return _array == null;
			}
		}

		public T this[int index]
		{
			get
			{
				return _array[Offset + index];
			}

			set
			{
				_array[Offset + index] = value;
			}
		}

		public T this[long index]
		{
			get
			{
				return _array[Offset + index];
			}

			set
			{
				_array[Offset + index] = value;
			}
		}

		public T Value
		{
			get
			{
				return this[0];
			}

			set
			{
				this[0] = value;
			}
		}

		public FakePtr(FakePtr<T> ptr, int offset)
		{
			Offset = ptr.Offset + offset;
			_array = ptr._array;
		}

		public FakePtr(T[] data, int offset)
		{
			Offset = offset;
			_array = data;
		}

		public FakePtr(T[] data): this(data, 0)
		{
		}

		public FakePtr(T value)
		{
			Offset = 0;
			_array = new T[1];
			_array[0] = value;
		}

		public void Clear(int count)
		{
			Array.Clear(_array, Offset, count);
		}

		public T GetAndIncrease()
		{
			var result = _array[Offset];
			++Offset;

			return result;
		}

		public void SetAndIncrease(T value)
		{
			_array[Offset] = value;
			++Offset;
		}

		public void Set(T value)
		{
			_array[Offset] = value;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, int offset)
		{
			return new FakePtr<T>(p._array) { Offset = p.Offset + offset };
		}

		public static FakePtr<T> operator -(FakePtr<T> p, int offset)
		{
			return p + -offset;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, uint offset)
		{
			return p + (int)offset;
		}

		public static FakePtr<T> operator -(FakePtr<T> p, uint offset)
		{
			return p - (int)offset;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, long offset)
		{
			return p + (int)offset;
		}

		public static FakePtr<T> operator -(FakePtr<T> p, long offset)
		{
			return p - (int)offset;
		}

		public static FakePtr<T> operator ++(FakePtr<T> p)
		{
			return p + 1;
		}

		public static FakePtr<T> CreateWithSize(int size)
		{
			var result = new FakePtr<T>(new T[size]);

			for (int i = 0; i < size; ++i)
			{
				result[i] = new T();
			}

			return result;
		}

		public static FakePtr<T> CreateWithSize(long size)
		{
			return CreateWithSize((int)size);
		}

		public static FakePtr<T> Create()
		{
			return CreateWithSize(1);
		}

		public void memset(T value, int count)
		{
			_array.Set(Offset, count, value);
		}

		public void memcpy(FakePtr<T> b, int count)
		{
			Array.Copy(b._array, b.Offset, _array, Offset, count);
		}

		public void memcpy(T[] b, int count)
		{
			Array.Copy(b, 0, _array, Offset, count);
		}
	}
}





namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class GifDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		private struct stbi__gif_lzw
		{
			public short prefix;
			public byte first;
			public byte suffix;
		}

		private int w;
		private int h;
		private byte[] _out_;
		private byte[] background;
		private byte[] history;
		private int flags;
		private int bgindex;
		private int ratio;
		private int transparent;
		private int eflags;
		private int delay;
		private readonly byte[] pal;
		private readonly byte[] lpal;
		private readonly stbi__gif_lzw[] codes = new stbi__gif_lzw[8192];
		private byte[] color_table;
		private int parse;
		private int step;
		private int lflags;
		private int start_x;
		private int start_y;
		private int max_x;
		private int max_y;
		private int cur_x;
		private int cur_y;
		private int line_size;

		private GifDecoder(Stream stream) : base(stream)
		{
			pal = new byte[256 * 4];
			lpal = new byte[256 * 4];
		}

		private void stbi__gif_parse_colortable(byte[] pal, int num_entries, int transp)
		{
			int i;
			for (i = 0; i < num_entries; ++i)
			{
				pal[i * 4 + 2] = stbi__get8();
				pal[i * 4 + 1] = stbi__get8();
				pal[i * 4] = stbi__get8();
				pal[i * 4 + 3] = (byte)(transp == i ? 0 : 255);
			}
		}

		private int stbi__gif_header(out int comp, int is_info)
		{
			byte version = 0;
			if (stbi__get8() != 'G' || stbi__get8() != 'I' || stbi__get8() != 'F' || stbi__get8() != '8')
				stbi__err("not GIF");
			version = stbi__get8();
			if (version != '7' && version != '9')
				stbi__err("not GIF");
			if (stbi__get8() != 'a')
				stbi__err("not GIF");
			w = stbi__get16le();
			h = stbi__get16le();
			flags = stbi__get8();
			bgindex = stbi__get8();
			ratio = stbi__get8();
			transparent = -1;

			comp = 4;
			if (is_info != 0)
				return 1;
			if ((flags & 0x80) != 0)
				stbi__gif_parse_colortable(pal, 2 << (flags & 7), -1);
			return 1;
		}

		private void stbi__out_gif_code(ushort code)
		{
			var idx = 0;
			if (codes[code].prefix >= 0)
				stbi__out_gif_code((ushort)codes[code].prefix);
			if (cur_y >= max_y)
				return;
			idx = cur_x + cur_y;
			history[idx / 4] = 1;
			var c = new FakePtr<byte>(color_table, codes[code].suffix * 4);
			if (c[3] > 128)
			{
				var p = new FakePtr<byte>(_out_, idx);
				p[0] = c[2];
				p[1] = c[1];
				p[2] = c[0];
				p[3] = c[3];
			}

			cur_x += 4;
			if (cur_x >= max_x)
			{
				cur_x = start_x;
				cur_y += step;
				while (cur_y >= max_y && parse > 0)
				{
					step = (1 << parse) * line_size;
					cur_y = start_y + (step >> 1);
					--parse;
				}
			}
		}

		private byte[] stbi__process_gif_raster()
		{
			byte lzw_cs = 0;
			var len = 0;
			var init_code = 0;
			uint first = 0;
			var codesize = 0;
			var codemask = 0;
			var avail = 0;
			var oldcode = 0;
			var bits = 0;
			var valid_bits = 0;
			var clear = 0;
			lzw_cs = stbi__get8();
			if (lzw_cs > 12)
				return null;
			clear = 1 << lzw_cs;
			first = 1;
			codesize = lzw_cs + 1;
			codemask = (1 << codesize) - 1;
			bits = 0;
			valid_bits = 0;
			for (init_code = 0; init_code < clear; init_code++)
			{
				codes[init_code].prefix = -1;
				codes[init_code].first = (byte)init_code;
				codes[init_code].suffix = (byte)init_code;
			}

			avail = clear + 2;
			oldcode = -1;
			len = 0;
			for (; ; )
				if (valid_bits < codesize)
				{
					if (len == 0)
					{
						len = stbi__get8();
						if (len == 0)
							return _out_;
					}

					--len;
					bits |= stbi__get8() << valid_bits;
					valid_bits += 8;
				}
				else
				{
					var code = bits & codemask;
					bits >>= codesize;
					valid_bits -= codesize;
					if (code == clear)
					{
						codesize = lzw_cs + 1;
						codemask = (1 << codesize) - 1;
						avail = clear + 2;
						oldcode = -1;
						first = 0;
					}
					else if (code == clear + 1)
					{
						stbi__skip(len);
						while ((len = stbi__get8()) > 0) stbi__skip(len);
						return _out_;
					}
					else if (code <= avail)
					{
						if (first != 0) stbi__err("no clear code");
						if (oldcode >= 0)
						{
							var idx = avail++;
							if (avail > 8192) stbi__err("too many codes");
							codes[idx].prefix = (short)oldcode;
							codes[idx].first = codes[oldcode].first;
							codes[idx].suffix = code == avail ? codes[idx].first : codes[code].first;
						}
						else if (code == avail)
						{
							stbi__err("illegal code in raster");
						}

						stbi__out_gif_code((ushort)code);
						if ((avail & codemask) == 0 && avail <= 0x0FFF)
						{
							codesize++;
							codemask = (1 << codesize) - 1;
						}

						oldcode = code;
					}
					else
					{
						stbi__err("illegal code in raster");
					}
				}
		}

		private byte[] stbi__gif_load_next(out int comp, FakePtr<byte>? two_back)
		{
			comp = 0;

			var dispose = 0;
			var first_frame = 0;
			var pi = 0;
			var pcount = 0;
			first_frame = 0;
			if (_out_ == null)
			{
				if (stbi__gif_header(out comp, 0) == 0)
					return null;
				pcount = w * h;
				_out_ = new byte[4 * pcount];
				Array.Clear(_out_, 0, _out_.Length);
				background = new byte[4 * pcount];
				Array.Clear(background, 0, background.Length);
				history = new byte[pcount];
				Array.Clear(history, 0, history.Length);
				first_frame = 1;
			}
			else
			{
				var ptr = new FakePtr<byte>(_out_);
				dispose = (eflags & 0x1C) >> 2;
				pcount = w * h;
				if (dispose == 3 && two_back == null) dispose = 2;
				if (dispose == 3)
				{
					for (pi = 0; pi < pcount; ++pi)
						if (history[pi] != 0)
							new FakePtr<byte>(ptr, pi * 4).memcpy(new FakePtr<byte>(two_back.Value, pi * 4), 4);
				}
				else if (dispose == 2)
				{
					for (pi = 0; pi < pcount; ++pi)
						if (history[pi] != 0)
							new FakePtr<byte>(ptr, pi * 4).memcpy(new FakePtr<byte>(background, pi * 4), 4);
				}

				new FakePtr<byte>(background).memcpy(ptr, 4 * w * h);
			}

			Array.Clear(history, 0, w * h);
			for (; ; )
			{
				var tag = (int)stbi__get8();
				switch (tag)
				{
					case 0x2C:
					{
						var x = 0;
						var y = 0;
						var w = 0;
						var h = 0;
						byte[] o;
						x = stbi__get16le();
						y = stbi__get16le();
						w = stbi__get16le();
						h = stbi__get16le();
						if (x + w > w || y + h > h)
							stbi__err("bad Image Descriptor");
						line_size = w * 4;
						start_x = x * 4;
						start_y = y * line_size;
						max_x = start_x + w * 4;
						max_y = start_y + h * line_size;
						cur_x = start_x;
						cur_y = start_y;
						if (w == 0)
							cur_y = max_y;
						lflags = stbi__get8();
						if ((lflags & 0x40) != 0)
						{
							step = 8 * line_size;
							parse = 3;
						}
						else
						{
							step = line_size;
							parse = 0;
						}

						if ((lflags & 0x80) != 0)
						{
							stbi__gif_parse_colortable(lpal, 2 << (lflags & 7),
								(eflags & 0x01) != 0 ? transparent : -1);
							color_table = lpal;
						}
						else if ((flags & 0x80) != 0)
						{
							color_table = pal;
						}
						else
						{
							stbi__err("missing color table");
						}

						o = stbi__process_gif_raster();
						if (o == null)
							return null;
						pcount = w * h;
						if (first_frame != 0 && bgindex > 0)
							for (pi = 0; pi < pcount; ++pi)
								if (history[pi] == 0)
								{
									pal[bgindex * 4 + 3] = 255;
									new FakePtr<byte>(_out_, pi * 4).memcpy(new FakePtr<byte>(pal, bgindex), 4);
								}

						return o;
					}
					case 0x21:
					{
						var len = 0;
						var ext = (int)stbi__get8();
						if (ext == 0xF9)
						{
							len = stbi__get8();
							if (len == 4)
							{
								eflags = stbi__get8();
								delay = 10 * stbi__get16le();
								if (transparent >= 0) pal[transparent * 4 + 3] = 255;
								if ((eflags & 0x01) != 0)
								{
									transparent = stbi__get8();
									if (transparent >= 0) pal[transparent * 4 + 3] = 0;
								}
								else
								{
									stbi__skip(1);
									transparent = -1;
								}
							}
							else
							{
								stbi__skip(len);
								break;
							}
						}

						while ((len = stbi__get8()) != 0) stbi__skip(len);
						break;
					}
					case 0x3B:
						return null;
					default:
						stbi__err("unknown code");
						break;
				}
			}
		}

	/*		private void* stbi__load_gif_main(int** delays, int* x, int* y, int* z, int* comp, int req_comp)
			{
				if ((IsGif(Stream)))
				{
					int layers = (int)(0);
					byte* u = null;
					byte* _out_ = null;
					byte* two_back = null;
					int stride = 0;
					if ((delays) != null)
					{
						*delays = null;
					}
					do
					{
						u = stbi__gif_load_next(comp, (int)(req_comp), two_back);
						if ((u) != null)
						{
							*x = (int)(w);
							*y = (int)(h);
							++layers;
							stride = (int)(w * h * 4);
							if ((_out_) != null)
							{
								_out_ = (byte*)(CRuntime.realloc(_out_, (ulong)(layers * stride)));
								if ((delays) != null)
								{
									*delays = (int*)(CRuntime.realloc(*delays, (ulong)(sizeof(int) * layers)));
								}
							}
							else
							{
								_out_ = (byte*)(Utility.stbi__malloc((ulong)(layers * stride)));
								if ((delays) != null)
								{
									*delays = (int*)(Utility.stbi__malloc((ulong)(layers * sizeof(int))));
								}
							}
							CRuntime.memcpy(_out_ + ((layers - 1) * stride), u, (ulong)(stride));
							if ((layers) >= (2))
							{
								two_back = _out_ - 2 * stride;
							}
							if ((delays) != null)
							{
								(*delays)[layers - 1U] = (int)(delay);
							}
						}
					}
					while (u != null);
					CRuntime.free(_out_);
					CRuntime.free(history);
					CRuntime.free(background);
					if (((req_comp) != 0) && (req_comp != 4))
						_out_ = stbi__convert_format(_out_, (int)(4), (int)(req_comp), (uint)(layers * w), (uint)(h));
					*z = (int)(layers);
					return _out_;
				}
				else
				{
					stbi__err("not GIF");
				}

			}*/

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			int comp;
			var u = stbi__gif_load_next(out comp, null);
			if (u == null) throw new Exception("could not decode gif");

			if (requiredComponents != null && requiredComponents.Value != ColorComponents.RedGreenBlueAlpha)
				u = Conversion.stbi__convert_format(u, 4, (int)requiredComponents.Value, (uint)w, (uint)h);

			return new ImageResult
			{
				Width = w,
				Height = h,
				SourceComponents = (ColorComponents)comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)comp,
				BitsPerChannel = 8,
				Data = u
			};
		}

		private static bool InternalTest(Stream stream)
		{
			var sz = 0;
			if (stream.stbi__get8() != 'G' || stream.stbi__get8() != 'I' || stream.stbi__get8() != 'F' ||
				stream.stbi__get8() != '8')
				return false;
			sz = stream.stbi__get8();
			if (sz != '9' && sz != '7')
				return false;
			if (stream.stbi__get8() != 'a')
				return false;
			return true;
		}

		public static bool Test(Stream stream)
		{
			var result = InternalTest(stream);
			stream.Rewind();
			return result;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new GifDecoder(stream);

			int comp;
			var r = decoder.stbi__gif_header(out comp, 1);
			stream.Rewind();
			if (r == 0) return null;

			return new ImageInfo
			{
				Width = decoder.w,
				Height = decoder.h,
				ColorComponents = (ColorComponents)comp,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new GifDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}



namespace StbImageSharp.Utility
{
	internal static class IOUtils
	{
		public static void Rewind(this Stream stream)
		{
			stream.Seek(0, SeekOrigin.Begin);
		}

		public static byte stbi__get8(this Stream s)
		{
			int b = s.ReadByte();
			if (b == -1)
			{
				throw new Exception("EOF");
			}

			return (byte)b;
		}

		public static int stbi__get16be(this Stream s)
		{
			int z = s.stbi__get8();
			return (z << 8) + s.stbi__get8();
		}

		public static uint stbi__get32be(this Stream s)
		{
			uint z = (uint)stbi__get16be(s);
			return (uint)((z << 16) + stbi__get16be(s));
		}

		public static int stbi__get16le(this Stream s)
		{
			int z = s.stbi__get8();
			return z + (s.stbi__get8() << 8);
		}

		public static uint stbi__get32le(this Stream s)
		{
			uint z = (uint)(stbi__get16le(s));
			return (uint)(z + (stbi__get16le(s) << 16));
		}

		public static void stbi__skip(this Stream s, int skip)
		{
			s.Seek(skip, SeekOrigin.Current);
		}
	}
}




namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	struct ImageInfo
	{
		public int Width;
		public int Height;
		public ColorComponents ColorComponents;
		public int BitsPerChannel;

		public static ImageInfo? FromStream(Stream stream)
		{
			ImageInfo? info = null;

			if (JpgDecoder.Test(stream))
			{
				info = JpgDecoder.Info(stream);
			}
			else if (PngDecoder.Test(stream))
			{
				info = PngDecoder.Info(stream);
			}
			else if (BmpDecoder.Test(stream))
			{
				info = BmpDecoder.Info(stream);
			}
			else if (GifDecoder.Test(stream))
			{
				info = GifDecoder.Info(stream);
			}
			else if (PsdDecoder.Test(stream))
			{
				info = PsdDecoder.Info(stream);
			}
			else if (TgaDecoder.Test(stream))
			{
				info = TgaDecoder.Info(stream);
			}

			return info;
		}
	}
}




namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class ImageResult
	{
		public int Width { get; set; }
		public int Height { get; set; }
		public ColorComponents ColorComponents { get; set; }
		public ColorComponents SourceComponents { get; set; }

		/// <summary>
		/// Either 8 or 16
		/// </summary>
		public int BitsPerChannel { get; set; }
		public byte[] Data { get; set; }

		public static ImageResult FromMemory(byte[] data, ColorComponents? requiredComponents = null, bool use8BitsPerChannel = true)
		{
			using (var stream = new MemoryStream(data))
			{
				return FromStream(stream, requiredComponents, use8BitsPerChannel);
			}
		}

		public static ImageResult FromStream(Stream stream, ColorComponents? requiredComponents = null, bool use8BitsPerChannel = true)
		{
			ImageResult result = null;
			if (JpgDecoder.Test(stream))
			{
				result = JpgDecoder.Decode(stream, requiredComponents);
			}
			else if (PngDecoder.Test(stream))
			{
				result = PngDecoder.Decode(stream, requiredComponents);
			}
			else if (BmpDecoder.Test(stream))
			{
				result = BmpDecoder.Decode(stream, requiredComponents);
			}
			else if (GifDecoder.Test(stream))
			{
				result = GifDecoder.Decode(stream, requiredComponents);
			}
			else if (PsdDecoder.Test(stream))
			{
				result = PsdDecoder.Decode(stream, requiredComponents);
			}
			else if (TgaDecoder.Test(stream))
			{
				result = TgaDecoder.Decode(stream, requiredComponents);
			}

			if (result == null)
			{
				Decoder.stbi__err("unknown image type");
			}

			if (use8BitsPerChannel && result.BitsPerChannel != 8)
			{
				result.Data = Conversion.stbi__convert_16_to_8(result.Data, result.Width, result.Height, (int)result.ColorComponents);
			}

			return result;
		}
	}
}





namespace StbImageSharp.Decoding
{
	[StructLayout(LayoutKind.Sequential)]
	internal struct img_comp
	{
		public int id;
		public int h, v;
		public int tq;
		public int hd, ha;
		public int dc_pred;

		public int x, y, w2, h2;
		public byte[] raw_data;
		public FakePtr<byte> data;
		public short[] raw_coeff;
		public FakePtr<short> coeff; // progressive only
		public byte[] linebuf;
		public int coeff_w, coeff_h; // number of 8x8 coefficient blocks
	}

	internal delegate void idct_block_kernel(FakePtr<byte> output, int out_stride, FakePtr<short> data);

	internal delegate void YCbCr_to_RGB_kernel(FakePtr<byte> output, FakePtr<byte> y, FakePtr<byte> pcb,
		FakePtr<byte> pcr, int count, int step);

	internal delegate FakePtr<byte> Resampler(FakePtr<byte> a, FakePtr<byte> b, FakePtr<byte> c, int d, int e);

	internal class stbi__resample
	{
		public int hs;
		public FakePtr<byte> line0;
		public FakePtr<byte> line1;
		public Resampler resample;
		public int vs;
		public int w_lores;
		public int ypos;
		public int ystep;
	}

#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class JpgDecoder : Decoder
	{
		private class stbi__huffman
		{
			public readonly ushort[] code = new ushort[256];
			public readonly int[] delta = new int[17];
			public readonly byte[] fast = new byte[1 << 9];
			public readonly uint[] maxcode = new uint[18];
			public readonly byte[] size = new byte[257];
			public readonly byte[] values = new byte[256];
		}

		private const int STBI__ZFAST_BITS = 9;

		private static readonly uint[] stbi__bmask =
			{0, 1, 3, 7, 15, 31, 63, 127, 255, 511, 1023, 2047, 4095, 8191, 16383, 32767, 65535};

		private static readonly int[] stbi__jbias =
			{0, -1, -3, -7, -15, -31, -63, -127, -255, -511, -1023, -2047, -4095, -8191, -16383, -32767};

		private static readonly byte[] stbi__jpeg_dezigzag =
		{
			0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7,
			14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46,
			53, 60, 61, 54, 47, 55, 62, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63
		};

		private readonly stbi__huffman[] huff_dc = new stbi__huffman[4];
		private readonly stbi__huffman[] huff_ac = new stbi__huffman[4];
		private readonly ushort[][] dequant;

		private readonly short[][] fast_ac;

		// sizes for components, interleaved MCUs
		private int img_h_max, img_v_max;
		private int img_mcu_x, img_mcu_y;
		private int img_mcu_w, img_mcu_h;

		// definition of jpeg image component
		private readonly img_comp[] img_comp = new img_comp[4];

		private uint code_buffer; // jpeg entropy-coded buffer
		private int code_bits; // number of valid bits
		private byte marker; // marker seen while filling entropy buffer
		private int nomore; // flag if we saw a marker so must stop

		private int progressive;
		private int spec_start;
		private int spec_end;
		private int succ_high;
		private int succ_low;
		private int eob_run;
		private int jfif;
		private int app14_color_transform; // Adobe APP14 tag
		private int rgb;

		private int scan_n;
		private readonly int[] order = new int[4];
		private int restart_interval, todo;

		// kernels
		private idct_block_kernel idct_block_kernel;
		private YCbCr_to_RGB_kernel YCbCr_to_RGB_kernel;
		private Resampler resample_row_hv_2_kernel;

		private JpgDecoder(Stream stream) : base(stream)
		{
			for (var i = 0; i < 4; ++i)
			{
				huff_ac[i] = new stbi__huffman();
				huff_dc[i] = new stbi__huffman();
			}

			for (var i = 0; i < img_comp.Length; ++i) img_comp[i] = new img_comp();

			fast_ac = new short[4][];
			for (var i = 0; i < fast_ac.Length; ++i) fast_ac[i] = new short[1 << STBI__ZFAST_BITS];

			dequant = new ushort[4][];
			for (var i = 0; i < dequant.Length; ++i) dequant[i] = new ushort[64];
		}

		private static int stbi__build_huffman(stbi__huffman h, int[] count)
		{
			var i = 0;
			var j = 0;
			var k = 0;
			uint code = 0;
			for (i = 0; i < 16; ++i)
				for (j = 0; j < count[i]; ++j)
					h.size[k++] = (byte)(i + 1);
			h.size[k] = 0;
			code = 0;
			k = 0;
			for (j = 1; j <= 16; ++j)
			{
				h.delta[j] = (int)(k - code);
				if (h.size[k] == j)
				{
					while (h.size[k] == j) h.code[k++] = (ushort)code++;
					if (code - 1 >= 1u << j)
						stbi__err("bad code lengths");
				}

				h.maxcode[j] = code << (16 - j);
				code <<= 1;
			}

			h.maxcode[j] = 0xffffffff;
			h.fast.Set((byte)255);
			for (i = 0; i < k; ++i)
			{
				var s = (int)h.size[i];
				if (s <= 9)
				{
					var c = h.code[i] << (9 - s);
					var m = 1 << (9 - s);
					for (j = 0; j < m; ++j) h.fast[c + j] = (byte)i;
				}
			}

			return 1;
		}

		private static void stbi__build_fast_ac(short[] fast_ac, stbi__huffman h)
		{
			var i = 0;
			for (i = 0; i < 1 << 9; ++i)
			{
				var fast = h.fast[i];
				fast_ac[i] = 0;
				if (fast < 255)
				{
					var rs = (int)h.values[fast];
					var run = (rs >> 4) & 15;
					var magbits = rs & 15;
					var len = (int)h.size[fast];
					if (magbits != 0 && len + magbits <= 9)
					{
						var k = ((i << len) & ((1 << 9) - 1)) >> (9 - magbits);
						var m = 1 << (magbits - 1);
						if (k < m)
							k += (int)((~0U << magbits) + 1);
						if (k >= -128 && k <= 127)
							fast_ac[i] = (short)(k * 256 + run * 16 + len + magbits);
					}
				}
			}
		}

		private void stbi__grow_buffer_unsafe()
		{
			do
			{
				var b = (uint)(nomore != 0 ? 0 : stbi__get8());
				if (b == 0xff)
				{
					var c = (int)stbi__get8();
					while (c == 0xff) c = stbi__get8();
					if (c != 0)
					{
						marker = (byte)c;
						nomore = 1;
						return;
					}
				}

				code_buffer |= b << (24 - code_bits);
				code_bits += 8;
			} while (code_bits <= 24);
		}

		private int stbi__jpeg_huff_decode(stbi__huffman h)
		{
			uint temp = 0;
			var c = 0;
			var k = 0;
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
			k = h.fast[c];
			if (k < 255)
			{
				var s = (int)h.size[k];
				if (s > code_bits)
					return -1;
				code_buffer <<= s;
				code_bits -= s;
				return h.values[k];
			}

			temp = code_buffer >> 16;
			for (k = 9 + 1; ; ++k)
				if (temp < h.maxcode[k])
					break;
			if (k == 17)
			{
				code_bits -= 16;
				return -1;
			}

			if (k > code_bits)
				return -1;
			c = (int)(((code_buffer >> (32 - k)) & stbi__bmask[k]) + h.delta[k]);
			code_bits -= k;
			code_buffer <<= k;
			return h.values[c];
		}

		private int stbi__extend_receive(int n)
		{
			uint k = 0;
			var sgn = 0;
			if (code_bits < n)
				stbi__grow_buffer_unsafe();
			sgn = (int)code_buffer >> 31;
			k = MathExtensions._lrotl(code_buffer, n);
			code_buffer = k & ~stbi__bmask[n];
			k &= stbi__bmask[n];
			code_bits -= n;
			return (int)(k + (stbi__jbias[n] & ~sgn));
		}

		private int stbi__jpeg_get_bits(int n)
		{
			uint k = 0;
			if (code_bits < n)
				stbi__grow_buffer_unsafe();
			k = MathExtensions._lrotl(code_buffer, n);
			code_buffer = k & ~stbi__bmask[n];
			k &= stbi__bmask[n];
			code_bits -= n;
			return (int)k;
		}

		private int stbi__jpeg_get_bit()
		{
			uint k = 0;
			if (code_bits < 1)
				stbi__grow_buffer_unsafe();
			k = code_buffer;
			code_buffer <<= 1;
			--code_bits;
			return (int)(k & 0x80000000);
		}

		private int stbi__jpeg_decode_block(short[] data, stbi__huffman hdc, stbi__huffman hac, short[] fac, int b,
			ushort[] dequant)
		{
			var diff = 0;
			var dc = 0;
			var k = 0;
			var t = 0;
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			t = stbi__jpeg_huff_decode(hdc);
			if (t < 0)
				stbi__err("bad huffman code");

			Array.Clear(data, 0, data.Length);
			diff = t != 0 ? stbi__extend_receive(t) : 0;
			dc = img_comp[b].dc_pred + diff;
			img_comp[b].dc_pred = dc;
			data[0] = (short)(dc * dequant[0]);
			k = 1;
			do
			{
				uint zig = 0;
				var c = 0;
				var r = 0;
				var s = 0;
				if (code_bits < 16)
					stbi__grow_buffer_unsafe();
				c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
				r = fac[c];
				if (r != 0)
				{
					k += (r >> 4) & 15;
					s = r & 15;
					code_buffer <<= s;
					code_bits -= s;
					zig = stbi__jpeg_dezigzag[k++];
					data[zig] = (short)((r >> 8) * dequant[zig]);
				}
				else
				{
					var rs = stbi__jpeg_huff_decode(hac);
					if (rs < 0)
						stbi__err("bad huffman code");
					s = rs & 15;
					r = rs >> 4;
					if (s == 0)
					{
						if (rs != 0xf0)
							break;
						k += 16;
					}
					else
					{
						k += r;
						zig = stbi__jpeg_dezigzag[k++];
						data[zig] = (short)(stbi__extend_receive(s) * dequant[zig]);
					}
				}
			} while (k < 64);

			return 1;
		}

		private int stbi__jpeg_decode_block_prog_dc(FakePtr<short> data, stbi__huffman hdc, int b)
		{
			var diff = 0;
			var dc = 0;
			var t = 0;
			if (spec_end != 0)
				stbi__err("can't merge dc and ac");
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			if (succ_high == 0)
			{
				data.Clear(64);
				t = stbi__jpeg_huff_decode(hdc);
				diff = t != 0 ? stbi__extend_receive(t) : 0;
				dc = img_comp[b].dc_pred + diff;
				img_comp[b].dc_pred = dc;
				data[0] = (short)(dc << succ_low);
			}
			else
			{
				if (stbi__jpeg_get_bit() != 0)
					data[0] += (short)(1 << succ_low);
			}

			return 1;
		}

		private int stbi__jpeg_decode_block_prog_ac(FakePtr<short> data, stbi__huffman hac, short[] fac)
		{
			var k = 0;
			if (spec_start == 0)
				stbi__err("can't merge dc and ac");
			if (succ_high == 0)
			{
				var shift = succ_low;
				if (eob_run != 0)
				{
					--eob_run;
					return 1;
				}

				k = spec_start;
				do
				{
					uint zig = 0;
					var c = 0;
					var r = 0;
					var s = 0;
					if (code_bits < 16)
						stbi__grow_buffer_unsafe();
					c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
					r = fac[c];
					if (r != 0)
					{
						k += (r >> 4) & 15;
						s = r & 15;
						code_buffer <<= s;
						code_bits -= s;
						zig = stbi__jpeg_dezigzag[k++];
						data[zig] = (short)((r >> 8) << shift);
					}
					else
					{
						var rs = stbi__jpeg_huff_decode(hac);
						if (rs < 0)
							stbi__err("bad huffman code");
						s = rs & 15;
						r = rs >> 4;
						if (s == 0)
						{
							if (r < 15)
							{
								eob_run = 1 << r;
								if (r != 0)
									eob_run += stbi__jpeg_get_bits(r);
								--eob_run;
								break;
							}

							k += 16;
						}
						else
						{
							k += r;
							zig = stbi__jpeg_dezigzag[k++];
							data[zig] = (short)(stbi__extend_receive(s) << shift);
						}
					}
				} while (k <= spec_end);
			}
			else
			{
				var bit = (short)(1 << succ_low);
				if (eob_run != 0)
				{
					--eob_run;
					for (k = spec_start; k <= spec_end; ++k)
					{
						var idx = stbi__jpeg_dezigzag[k];
						var value = data[idx];
						if (value != 0)
							if (stbi__jpeg_get_bit() != 0)
								if ((value & bit) == 0)
								{
									if (value > 0)
										data[idx] += bit;
									else
										data[idx] -= bit;
								}
					}
				}
				else
				{
					k = spec_start;
					do
					{
						var r = 0;
						var s = 0;
						var rs = stbi__jpeg_huff_decode(hac);
						if (rs < 0)
							stbi__err("bad huffman code");
						s = rs & 15;
						r = rs >> 4;
						if (s == 0)
						{
							if (r < 15)
							{
								eob_run = (1 << r) - 1;
								if (r != 0)
									eob_run += stbi__jpeg_get_bits(r);
								r = 64;
							}
						}
						else
						{
							if (s != 1)
								stbi__err("bad huffman code");
							if (stbi__jpeg_get_bit() != 0)
								s = bit;
							else
								s = -bit;
						}

						while (k <= spec_end)
						{
							var idx = stbi__jpeg_dezigzag[k++];
							var value = data[idx];
							if (value != 0)
							{
								if (stbi__jpeg_get_bit() != 0)
									if ((value & bit) == 0)
									{
										if (value > 0)
											data[idx] += bit;
										else
											data[idx] -= bit;
									}
							}
							else
							{
								if (r == 0)
								{
									data[idx] = (short)s;
									break;
								}

								--r;
							}
						}
					} while (k <= spec_end);
				}
			}

			return 1;
		}

		private static byte stbi__clamp(int x)
		{
			if (x < 0)
				return 0;
			if (x > 255)
				return 255;

			return (byte)x;
		}

		private static void stbi__idct_block(FakePtr<byte> _out_, int out_stride, FakePtr<short> data)
		{
			var i = 0;
			var val = new int[64];
			var v = new FakePtr<int>(val);
			FakePtr<byte> o;
			var d = data;
			for (i = 0; i < 8; ++i, ++d, ++v)
				if (d[8] == 0 && d[16] == 0 && d[24] == 0 && d[32] == 0 && d[40] == 0 && d[48] == 0 && d[56] == 0)
				{
					var dcterm = d[0] * 4;
					v[0] = v[8] = v[16] = v[24] = v[32] = v[40] = v[48] = v[56] = dcterm;
				}
				else
				{
					var t0 = 0;
					var t1 = 0;
					var t2 = 0;
					var t3 = 0;
					var p1 = 0;
					var p2 = 0;
					var p3 = 0;
					var p4 = 0;
					var p5 = 0;
					var x0 = 0;
					var x1 = 0;
					var x2 = 0;
					var x3 = 0;
					p2 = d[16];
					p3 = d[48];
					p1 = (p2 + p3) * (int)(0.5411961f * 4096 + 0.5);
					t2 = p1 + p3 * (int)(-1.847759065f * 4096 + 0.5);
					t3 = p1 + p2 * (int)(0.765366865f * 4096 + 0.5);
					p2 = d[0];
					p3 = d[32];
					t0 = (p2 + p3) * 4096;
					t1 = (p2 - p3) * 4096;
					x0 = t0 + t3;
					x3 = t0 - t3;
					x1 = t1 + t2;
					x2 = t1 - t2;
					t0 = d[56];
					t1 = d[40];
					t2 = d[24];
					t3 = d[8];
					p3 = t0 + t2;
					p4 = t1 + t3;
					p1 = t0 + t3;
					p2 = t1 + t2;
					p5 = (p3 + p4) * (int)(1.175875602f * 4096 + 0.5);
					t0 = t0 * (int)(0.298631336f * 4096 + 0.5);
					t1 = t1 * (int)(2.053119869f * 4096 + 0.5);
					t2 = t2 * (int)(3.072711026f * 4096 + 0.5);
					t3 = t3 * (int)(1.501321110f * 4096 + 0.5);
					p1 = p5 + p1 * (int)(-0.899976223f * 4096 + 0.5);
					p2 = p5 + p2 * (int)(-2.562915447f * 4096 + 0.5);
					p3 = p3 * (int)(-1.961570560f * 4096 + 0.5);
					p4 = p4 * (int)(-0.390180644f * 4096 + 0.5);
					t3 += p1 + p4;
					t2 += p2 + p3;
					t1 += p2 + p4;
					t0 += p1 + p3;
					x0 += 512;
					x1 += 512;
					x2 += 512;
					x3 += 512;
					v[0] = (x0 + t3) >> 10;
					v[56] = (x0 - t3) >> 10;
					v[8] = (x1 + t2) >> 10;
					v[48] = (x1 - t2) >> 10;
					v[16] = (x2 + t1) >> 10;
					v[40] = (x2 - t1) >> 10;
					v[24] = (x3 + t0) >> 10;
					v[32] = (x3 - t0) >> 10;
				}

			for (i = 0, v = new FakePtr<int>(val), o = _out_; i < 8; ++i, v += 8, o += out_stride)
			{
				var t0 = 0;
				var t1 = 0;
				var t2 = 0;
				var t3 = 0;
				var p1 = 0;
				var p2 = 0;
				var p3 = 0;
				var p4 = 0;
				var p5 = 0;
				var x0 = 0;
				var x1 = 0;
				var x2 = 0;
				var x3 = 0;
				p2 = v[2];
				p3 = v[6];
				p1 = (p2 + p3) * (int)(0.5411961f * 4096 + 0.5);
				t2 = p1 + p3 * (int)(-1.847759065f * 4096 + 0.5);
				t3 = p1 + p2 * (int)(0.765366865f * 4096 + 0.5);
				p2 = v[0];
				p3 = v[4];
				t0 = (p2 + p3) * 4096;
				t1 = (p2 - p3) * 4096;
				x0 = t0 + t3;
				x3 = t0 - t3;
				x1 = t1 + t2;
				x2 = t1 - t2;
				t0 = v[7];
				t1 = v[5];
				t2 = v[3];
				t3 = v[1];
				p3 = t0 + t2;
				p4 = t1 + t3;
				p1 = t0 + t3;
				p2 = t1 + t2;
				p5 = (p3 + p4) * (int)(1.175875602f * 4096 + 0.5);
				t0 = t0 * (int)(0.298631336f * 4096 + 0.5);
				t1 = t1 * (int)(2.053119869f * 4096 + 0.5);
				t2 = t2 * (int)(3.072711026f * 4096 + 0.5);
				t3 = t3 * (int)(1.501321110f * 4096 + 0.5);
				p1 = p5 + p1 * (int)(-0.899976223f * 4096 + 0.5);
				p2 = p5 + p2 * (int)(-2.562915447f * 4096 + 0.5);
				p3 = p3 * (int)(-1.961570560f * 4096 + 0.5);
				p4 = p4 * (int)(-0.390180644f * 4096 + 0.5);
				t3 += p1 + p4;
				t2 += p2 + p3;
				t1 += p2 + p4;
				t0 += p1 + p3;
				x0 += 65536 + (128 << 17);
				x1 += 65536 + (128 << 17);
				x2 += 65536 + (128 << 17);
				x3 += 65536 + (128 << 17);
				o[0] = stbi__clamp((x0 + t3) >> 17);
				o[7] = stbi__clamp((x0 - t3) >> 17);
				o[1] = stbi__clamp((x1 + t2) >> 17);
				o[6] = stbi__clamp((x1 - t2) >> 17);
				o[2] = stbi__clamp((x2 + t1) >> 17);
				o[5] = stbi__clamp((x2 - t1) >> 17);
				o[3] = stbi__clamp((x3 + t0) >> 17);
				o[4] = stbi__clamp((x3 - t0) >> 17);
			}
		}

		private byte stbi__get_marker()
		{
			byte x = 0;
			if (marker != 0xff)
			{
				x = marker;
				marker = 0xff;
				return x;
			}

			x = stbi__get8();
			if (x != 0xff)
				return 0xff;
			while (x == 0xff) x = stbi__get8();
			return x;
		}

		private void stbi__jpeg_reset()
		{
			code_bits = 0;
			code_buffer = 0;
			nomore = 0;
			img_comp[0].dc_pred = img_comp[1].dc_pred = img_comp[2].dc_pred = img_comp[3].dc_pred = 0;
			marker = 0xff;
			todo = restart_interval != 0 ? restart_interval : 0x7fffffff;
			eob_run = 0;
		}

		private int stbi__parse_entropy_coded_data()
		{
			stbi__jpeg_reset();
			if (progressive == 0)
			{
				if (scan_n == 1)
				{
					var i = 0;
					var j = 0;
					var data = new short[64];
					var n = order[0];
					var w = (img_comp[n].x + 7) >> 3;
					var h = (img_comp[n].y + 7) >> 3;
					for (j = 0; j < h; ++j)
						for (i = 0; i < w; ++i)
						{
							var ha = img_comp[n].ha;
							if (stbi__jpeg_decode_block(data, huff_dc[img_comp[n].hd], huff_ac[ha], fast_ac[ha], n,
									dequant[img_comp[n].tq]) == 0)
								return 0;
							idct_block_kernel(new FakePtr<byte>(img_comp[n].data, img_comp[n].w2 * j * 8 + i * 8),
								img_comp[n].w2,
								new FakePtr<short>(data));
							if (--todo <= 0)
							{
								if (code_bits < 24)
									stbi__grow_buffer_unsafe();
								if (!(marker >= 0xd0 && marker <= 0xd7))
									return 1;
								stbi__jpeg_reset();
							}
						}

					return 1;
				}
				else
				{
					var i = 0;
					var j = 0;
					var k = 0;
					var x = 0;
					var y = 0;
					var data = new short[64];
					for (j = 0; j < img_mcu_y; ++j)
						for (i = 0; i < img_mcu_x; ++i)
						{
							for (k = 0; k < scan_n; ++k)
							{
								var n = order[k];
								for (y = 0; y < img_comp[n].v; ++y)
									for (x = 0; x < img_comp[n].h; ++x)
									{
										var x2 = (i * img_comp[n].h + x) * 8;
										var y2 = (j * img_comp[n].v + y) * 8;
										var ha = img_comp[n].ha;
										if (stbi__jpeg_decode_block(data, huff_dc[img_comp[n].hd], huff_ac[ha], fast_ac[ha], n,
												dequant[img_comp[n].tq]) == 0)
											return 0;
										idct_block_kernel(new FakePtr<byte>(img_comp[n].data,
												img_comp[n].w2 * y2 + x2), img_comp[n].w2,
											new FakePtr<short>(data));
									}
							}

							if (--todo <= 0)
							{
								if (code_bits < 24)
									stbi__grow_buffer_unsafe();
								if (!(marker >= 0xd0 && marker <= 0xd7))
									return 1;
								stbi__jpeg_reset();
							}
						}

					return 1;
				}
			}

			if (scan_n == 1)
			{
				var i = 0;
				var j = 0;
				var n = order[0];
				var w = (img_comp[n].x + 7) >> 3;
				var h = (img_comp[n].y + 7) >> 3;
				for (j = 0; j < h; ++j)
					for (i = 0; i < w; ++i)
					{
						var data = new FakePtr<short>(img_comp[n].coeff, 64 * (i + j * img_comp[n].coeff_w));
						if (spec_start == 0)
						{
							if (stbi__jpeg_decode_block_prog_dc(data, huff_dc[img_comp[n].hd], n) == 0)
								return 0;
						}
						else
						{
							var ha = img_comp[n].ha;
							if (stbi__jpeg_decode_block_prog_ac(data, huff_ac[ha], fast_ac[ha]) == 0)
								return 0;
						}

						if (--todo <= 0)
						{
							if (code_bits < 24)
								stbi__grow_buffer_unsafe();
							if (!(marker >= 0xd0 && marker <= 0xd7))
								return 1;
							stbi__jpeg_reset();
						}
					}

				return 1;
			}
			else
			{
				var i = 0;
				var j = 0;
				var k = 0;
				var x = 0;
				var y = 0;
				for (j = 0; j < img_mcu_y; ++j)
					for (i = 0; i < img_mcu_x; ++i)
					{
						for (k = 0; k < scan_n; ++k)
						{
							var n = order[k];
							for (y = 0; y < img_comp[n].v; ++y)
								for (x = 0; x < img_comp[n].h; ++x)
								{
									var x2 = i * img_comp[n].h + x;
									var y2 = j * img_comp[n].v + y;
									var data = new FakePtr<short>(img_comp[n].coeff, 64 * (x2 + y2 * img_comp[n].coeff_w));
									if (stbi__jpeg_decode_block_prog_dc(data, huff_dc[img_comp[n].hd], n) == 0)
										return 0;
								}
						}

						if (--todo <= 0)
						{
							if (code_bits < 24)
								stbi__grow_buffer_unsafe();
							if (!(marker >= 0xd0 && marker <= 0xd7))
								return 1;
							stbi__jpeg_reset();
						}
					}

				return 1;
			}
		}

		private static void stbi__jpeg_dequantize(FakePtr<short> data, ushort[] dequant)
		{
			var i = 0;
			for (i = 0; i < 64; ++i) data[i] *= (short)dequant[i];
		}

		private void stbi__jpeg_finish()
		{
			if (progressive != 0)
			{
				var i = 0;
				var j = 0;
				var n = 0;
				for (n = 0; n < img_n; ++n)
				{
					var w = (img_comp[n].x + 7) >> 3;
					var h = (img_comp[n].y + 7) >> 3;
					for (j = 0; j < h; ++j)
						for (i = 0; i < w; ++i)
						{
							var data = new FakePtr<short>(img_comp[n].coeff, 64 * (i + j * img_comp[n].coeff_w));
							stbi__jpeg_dequantize(data, dequant[img_comp[n].tq]);
							idct_block_kernel(new FakePtr<byte>(img_comp[n].data, img_comp[n].w2 * j * 8 + i * 8),
								img_comp[n].w2,
								data);
						}
				}
			}
		}

		private int stbi__process_marker(int m)
		{
			var L = 0;
			switch (m)
			{
				case 0xff:
					stbi__err("expected marker");
					break;
				case 0xDD:
					if (stbi__get16be() != 4)
						stbi__err("bad DRI len");
					restart_interval = stbi__get16be();
					return 1;
				case 0xDB:
					L = stbi__get16be() - 2;
					while (L > 0)
					{
						var q = (int)stbi__get8();
						var p = q >> 4;
						var sixteen = p != 0 ? 1 : 0;
						var t = q & 15;
						var i = 0;
						if (p != 0 && p != 1)
							stbi__err("bad DQT type");
						if (t > 3)
							stbi__err("bad DQT table");
						for (i = 0; i < 64; ++i)
							dequant[t][stbi__jpeg_dezigzag[i]] =
								(ushort)(sixteen != 0 ? stbi__get16be() : stbi__get8());
						L -= sixteen != 0 ? 129 : 65;
					}

					return L == 0 ? 1 : 0;
				case 0xC4:
					L = stbi__get16be() - 2;
					while (L > 0)
					{
						byte[] v;
						var sizes = new int[16];
						var i = 0;
						var n = 0;
						var q = (int)stbi__get8();
						var tc = q >> 4;
						var th = q & 15;
						if (tc > 1 || th > 3)
							stbi__err("bad DHT header");
						for (i = 0; i < 16; ++i)
						{
							sizes[i] = stbi__get8();
							n += sizes[i];
						}

						L -= 17;
						if (tc == 0)
						{
							if (stbi__build_huffman(huff_dc[th], sizes) == 0)
								return 0;
							v = huff_dc[th].values;
						}
						else
						{
							if (stbi__build_huffman(huff_ac[th], sizes) == 0)
								return 0;
							v = huff_ac[th].values;
						}

						for (i = 0; i < n; ++i) v[i] = stbi__get8();
						if (tc != 0)
							stbi__build_fast_ac(fast_ac[th], huff_ac[th]);
						L -= n;
					}

					return L == 0 ? 1 : 0;
			}

			if (m >= 0xE0 && m <= 0xEF || m == 0xFE)
			{
				L = stbi__get16be();
				if (L < 2)
				{
					if (m == 0xFE)
						stbi__err("bad COM len");
					else
						stbi__err("bad APP len");
				}

				L -= 2;
				if (m == 0xE0 && L >= 5)
				{
					var tag = new byte[5];
					tag[0] = (byte)'J';
					tag[1] = (byte)'F';
					tag[2] = (byte)'I';
					tag[3] = (byte)'F';
					tag[4] = (byte)'\0';
					var ok = 1;
					var i = 0;
					for (i = 0; i < 5; ++i)
						if (stbi__get8() != tag[i])
							ok = 0;
					L -= 5;
					if (ok != 0)
						jfif = 1;
				}
				else if (m == 0xEE && L >= 12)
				{
					var tag = new byte[6];
					tag[0] = (byte)'A';
					tag[1] = (byte)'d';
					tag[2] = (byte)'o';
					tag[3] = (byte)'b';
					tag[4] = (byte)'e';
					tag[5] = (byte)'\0';
					var ok = 1;
					var i = 0;
					for (i = 0; i < 6; ++i)
						if (stbi__get8() != tag[i])
							ok = 0;
					L -= 6;
					if (ok != 0)
					{
						stbi__get8();
						stbi__get16be();
						stbi__get16be();
						app14_color_transform = stbi__get8();
						L -= 6;
					}
				}

				stbi__skip(L);
				return 1;
			}

			return 0;
		}

		private int stbi__process_scan_header()
		{
			var i = 0;
			var Ls = stbi__get16be();
			scan_n = stbi__get8();
			if (scan_n < 1 || scan_n > 4 || scan_n > img_n)
				stbi__err("bad SOS component count");
			if (Ls != 6 + 2 * scan_n)
				stbi__err("bad SOS len");
			for (i = 0; i < scan_n; ++i)
			{
				var id = (int)stbi__get8();
				var which = 0;
				var q = (int)stbi__get8();
				for (which = 0; which < img_n; ++which)
					if (img_comp[which].id == id)
						break;
				if (which == img_n)
					return 0;
				img_comp[which].hd = q >> 4;
				if (img_comp[which].hd > 3)
					stbi__err("bad DC huff");
				img_comp[which].ha = q & 15;
				if (img_comp[which].ha > 3)
					stbi__err("bad AC huff");
				order[i] = which;
			}

			{
				var aa = 0;
				spec_start = stbi__get8();
				spec_end = stbi__get8();
				aa = stbi__get8();
				succ_high = aa >> 4;
				succ_low = aa & 15;
				if (progressive != 0)
				{
					if (spec_start > 63 || spec_end > 63 || spec_start > spec_end || succ_high > 13 || succ_low > 13)
						stbi__err("bad SOS");
				}
				else
				{
					if (spec_start != 0)
						stbi__err("bad SOS");
					if (succ_high != 0 || succ_low != 0)
						stbi__err("bad SOS");
					spec_end = 63;
				}
			}

			return 1;
		}

		private int stbi__free_jpeg_components(int ncomp, int why)
		{
			var i = 0;
			for (i = 0; i < ncomp; ++i)
			{
				if (img_comp[i].raw_data != null)
				{
					img_comp[i].raw_data = null;
					img_comp[i].data = FakePtr<byte>.Null;
				}

				if (img_comp[i].raw_coeff != null)
				{
					img_comp[i].raw_coeff = null;
					img_comp[i].coeff = FakePtr<short>.Null;
				}

				if (img_comp[i].linebuf != null) img_comp[i].linebuf = null;
			}

			return why;
		}

		private int stbi__process_frame_header(int scan)
		{
			var Lf = 0;
			var p = 0;
			var i = 0;
			var q = 0;
			var h_max = 1;
			var v_max = 1;
			var c = 0;
			Lf = stbi__get16be();
			if (Lf < 11)
				stbi__err("bad SOF len");
			p = stbi__get8();
			if (p != 8)
				stbi__err("only 8-bit");
			img_y = stbi__get16be();
			if (img_y == 0)
				stbi__err("no header height");
			img_x = stbi__get16be();
			if (img_x == 0)
				stbi__err("0 width");
			c = stbi__get8();
			if (c != 3 && c != 1 && c != 4)
				stbi__err("bad component count");
			img_n = c;
			for (i = 0; i < c; ++i)
			{
				img_comp[i].data = FakePtr<byte>.Null;
				img_comp[i].linebuf = null;
			}

			if (Lf != 8 + 3 * img_n)
				stbi__err("bad SOF len");
			rgb = 0;
			for (i = 0; i < img_n; ++i)
			{
				var rgb = new byte[3];
				rgb[0] = (byte)'R';
				rgb[1] = (byte)'G';
				rgb[2] = (byte)'B';
				img_comp[i].id = stbi__get8();
				if (img_n == 3 && img_comp[i].id == rgb[i])
					++this.rgb;
				q = stbi__get8();
				img_comp[i].h = q >> 4;
				if (img_comp[i].h == 0 || img_comp[i].h > 4)
					stbi__err("bad H");
				img_comp[i].v = q & 15;
				if (img_comp[i].v == 0 || img_comp[i].v > 4)
					stbi__err("bad V");
				img_comp[i].tq = stbi__get8();
				if (img_comp[i].tq > 3)
					stbi__err("bad TQ");
			}

			if (scan != STBI__SCAN_load)
				return 1;
			for (i = 0; i < img_n; ++i)
			{
				if (img_comp[i].h > h_max)
					h_max = img_comp[i].h;
				if (img_comp[i].v > v_max)
					v_max = img_comp[i].v;
			}

			img_h_max = h_max;
			img_v_max = v_max;
			img_mcu_w = h_max * 8;
			img_mcu_h = v_max * 8;
			img_mcu_x = (img_x + img_mcu_w - 1) / img_mcu_w;
			img_mcu_y = (img_y + img_mcu_h - 1) / img_mcu_h;
			for (i = 0; i < img_n; ++i)
			{
				img_comp[i].x = (img_x * img_comp[i].h + h_max - 1) / h_max;
				img_comp[i].y = (img_y * img_comp[i].v + v_max - 1) / v_max;
				img_comp[i].w2 = img_mcu_x * img_comp[i].h * 8;
				img_comp[i].h2 = img_mcu_y * img_comp[i].v * 8;
				img_comp[i].coeff = FakePtr<short>.Null;
				img_comp[i].raw_coeff = null;
				img_comp[i].linebuf = null;
				img_comp[i].raw_data = new byte[img_comp[i].w2 * img_comp[i].h2 + 15];
				img_comp[i].data = new FakePtr<byte>(img_comp[i].raw_data);
				if (progressive != 0)
				{
					img_comp[i].coeff_w = img_comp[i].w2 / 8;
					img_comp[i].coeff_h = img_comp[i].h2 / 8;
					img_comp[i].raw_coeff = new short[img_comp[i].w2 * img_comp[i].h2 + 15];
					img_comp[i].coeff = new FakePtr<short>(img_comp[i].raw_coeff);
				}
			}

			return 1;
		}

		private bool stbi__decode_jpeg_header(int scan)
		{
			var m = 0;
			jfif = 0;
			app14_color_transform = -1;
			marker = 0xff;
			m = stbi__get_marker();
			if (!(m == 0xd8))
			{
				if (scan == STBI__SCAN_type)
					return false;
				stbi__err("no SOI");
			}

			if (scan == STBI__SCAN_type)
				return true;
			m = stbi__get_marker();
			while (!(m == 0xc0 || m == 0xc1 || m == 0xc2))
			{
				if (stbi__process_marker(m) == 0)
					return false;
				m = stbi__get_marker();
				while (m == 0xff)
				{
					if (stbi__at_eof())
						stbi__err("no SOF");
					m = stbi__get_marker();
				}
			}

			progressive = m == 0xc2 ? 1 : 0;
			if (stbi__process_frame_header(scan) == 0)
				return false;
			return true;
		}

		private int stbi__decode_jpeg_image()
		{
			var m = 0;
			for (m = 0; m < 4; m++)
			{
				img_comp[m].raw_data = null;
				img_comp[m].raw_coeff = null;
			}

			restart_interval = 0;
			if (!stbi__decode_jpeg_header(STBI__SCAN_load))
				return 0;
			m = stbi__get_marker();
			while (!(m == 0xd9))
			{
				if (m == 0xda)
				{
					if (stbi__process_scan_header() == 0)
						return 0;
					if (stbi__parse_entropy_coded_data() == 0)
						return 0;
					if (marker == 0xff)
						while (!stbi__at_eof())
						{
							var x = (int)stbi__get8();
							if (x == 255)
							{
								marker = stbi__get8();
								break;
							}
						}
				}
				else if (m == 0xdc)
				{
					var Ld = stbi__get16be();
					var NL = (uint)stbi__get16be();
					if (Ld != 4)
						stbi__err("bad DNL len");
					if (NL != img_y)
						stbi__err("bad DNL height");
				}
				else
				{
					if (stbi__process_marker(m) == 0)
						return 0;
				}

				m = stbi__get_marker();
			}

			if (progressive != 0)
				stbi__jpeg_finish();
			return 1;
		}

		private static FakePtr<byte> resample_row_1(FakePtr<byte> _out_, FakePtr<byte> in_near, FakePtr<byte> in_far,
			int w, int hs)
		{
			return in_near;
		}

		private static FakePtr<byte> stbi__resample_row_v_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			for (i = 0; i < w; ++i) _out_[i] = (byte)((3 * in_near[i] + in_far[i] + 2) >> 2);
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_h_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var input = in_near;
			if (w == 1)
			{
				_out_[0] = _out_[1] = input[0];
				return _out_;
			}

			_out_[0] = input[0];
			_out_[1] = (byte)((input[0] * 3 + input[1] + 2) >> 2);
			for (i = 1; i < w - 1; ++i)
			{
				var n = 3 * input[i] + 2;
				_out_[i * 2 + 0] = (byte)((n + input[i - 1]) >> 2);
				_out_[i * 2 + 1] = (byte)((n + input[i + 1]) >> 2);
			}

			_out_[i * 2 + 0] = (byte)((input[w - 2] * 3 + input[w - 1] + 2) >> 2);
			_out_[i * 2 + 1] = input[w - 1];
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_hv_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var t0 = 0;
			var t1 = 0;
			if (w == 1)
			{
				_out_[0] = _out_[1] = (byte)((3 * in_near[0] + in_far[0] + 2) >> 2);
				return _out_;
			}

			t1 = 3 * in_near[0] + in_far[0];
			_out_[0] = (byte)((t1 + 2) >> 2);
			for (i = 1; i < w; ++i)
			{
				t0 = t1;
				t1 = 3 * in_near[i] + in_far[i];
				_out_[i * 2 - 1] = (byte)((3 * t0 + t1 + 8) >> 4);
				_out_[i * 2] = (byte)((3 * t1 + t0 + 8) >> 4);
			}

			_out_[w * 2 - 1] = (byte)((t1 + 2) >> 2);
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_generic(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var j = 0;
			for (i = 0; i < w; ++i)
				for (j = 0; j < hs; ++j)
					_out_[i * hs + j] = in_near[i];
			return _out_;
		}

		private static void stbi__YCbCr_to_RGB_row(FakePtr<byte> _out_, FakePtr<byte> y, FakePtr<byte> pcb,
			FakePtr<byte> pcr, int count, int step)
		{
			var i = 0;
			for (i = 0; i < count; ++i)
			{
				var y_fixed = (y[i] << 20) + (1 << 19);
				var r = 0;
				var g = 0;
				var b = 0;
				var cr = pcr[i] - 128;
				var cb = pcb[i] - 128;
				r = y_fixed + cr * ((int)(1.40200f * 4096.0f + 0.5f) << 8);
				g = (int)(y_fixed + cr * -((int)(0.71414f * 4096.0f + 0.5f) << 8) +
						   ((cb * -((int)(0.34414f * 4096.0f + 0.5f) << 8)) & 0xffff0000));
				b = y_fixed + cb * ((int)(1.77200f * 4096.0f + 0.5f) << 8);
				r >>= 20;
				g >>= 20;
				b >>= 20;

				_out_[0] = stbi__clamp(r);
				_out_[1] = stbi__clamp(g);
				_out_[2] = stbi__clamp(b);
				_out_[3] = 255;
				_out_ += step;
			}
		}

		private void stbi__setup_jpeg()
		{
			idct_block_kernel = stbi__idct_block;
			YCbCr_to_RGB_kernel = stbi__YCbCr_to_RGB_row;
			resample_row_hv_2_kernel = stbi__resample_row_hv_2;
		}

		private void stbi__cleanup_jpeg()
		{
			stbi__free_jpeg_components(img_n, 0);
		}

		private static byte stbi__blinn_8x8(byte x, byte y)
		{
			var t = (uint)(x * y + 128);
			return (byte)((t + (t >> 8)) >> 8);
		}

		private byte[] load_jpeg_image(out int out_x, out int out_y, out int comp, int req_comp)
		{
			out_x = out_y = comp = 0;

			var n = 0;
			var decode_n = 0;
			var is_rgb = 0;
			img_n = 0;
			if (req_comp < 0 || req_comp > 4)
				stbi__err("bad req_comp");
			if (stbi__decode_jpeg_image() == 0)
			{
				stbi__cleanup_jpeg();
				return null;
			}

			n = req_comp != 0 ? req_comp : img_n >= 3 ? 3 : 1;
			is_rgb = img_n == 3 && (rgb == 3 || app14_color_transform == 0 && jfif == 0) ? 1 : 0;
			if (img_n == 3 && n < 3 && is_rgb == 0)
				decode_n = 1;
			else
				decode_n = img_n;
			{
				var k = 0;
				uint i = 0;
				uint j = 0;
				byte[] output;
				var coutput = new FakePtr<byte>[4];
				coutput[0] = FakePtr<byte>.Null;
				coutput[1] = FakePtr<byte>.Null;
				coutput[2] = FakePtr<byte>.Null;
				coutput[3] = FakePtr<byte>.Null;
				var res_comp = new stbi__resample[4];
				for (var kkk = 0; kkk < res_comp.Length; ++kkk)
					res_comp[kkk] = new stbi__resample();
				for (k = 0; k < decode_n; ++k)
				{
					var r = res_comp[k];
					img_comp[k].linebuf = new byte[img_x + 3];
					r.hs = img_h_max / img_comp[k].h;
					r.vs = img_v_max / img_comp[k].v;
					r.ystep = r.vs >> 1;
					r.w_lores = (img_x + r.hs - 1) / r.hs;
					r.ypos = 0;
					r.line0 = r.line1 = img_comp[k].data;
					if (r.hs == 1 && r.vs == 1)
						r.resample = resample_row_1;
					else if (r.hs == 1 && r.vs == 2)
						r.resample = stbi__resample_row_v_2;
					else if (r.hs == 2 && r.vs == 1)
						r.resample = stbi__resample_row_h_2;
					else if (r.hs == 2 && r.vs == 2)
						r.resample = resample_row_hv_2_kernel;
					else
						r.resample = stbi__resample_row_generic;
				}

				output = new byte[n * img_x * img_y];
				var ptr = new FakePtr<byte>(output);
				for (j = (uint)0; j < img_y; ++j)
				{
					var _out_ = ptr + n * img_x * j;
					for (k = 0; k < decode_n; ++k)
					{
						var r = res_comp[k];
						var y_bot = r.ystep >= r.vs >> 1 ? 1 : 0;
						coutput[k] = r.resample(new FakePtr<byte>(img_comp[k].linebuf),
							y_bot != 0 ? r.line1 : r.line0,
							y_bot != 0 ? r.line0 : r.line1,
							r.w_lores, r.hs);
						if (++r.ystep >= r.vs)
						{
							r.ystep = 0;
							r.line0 = r.line1;
							if (++r.ypos < img_comp[k].y)
								r.line1 += img_comp[k].w2;
						}
					}

					if (n >= 3)
					{
						var y = coutput[0];
						if (img_n == 3)
						{
							if (is_rgb != 0)
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_[0] = y[i];
									_out_[1] = coutput[1][i];
									_out_[2] = coutput[2][i];
									_out_[3] = 255;
									_out_ += n;
								}
							else
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
						}
						else if (img_n == 4)
						{
							if (app14_color_transform == 0)
							{
								for (i = (uint)0; i < img_x; ++i)
								{
									var m = coutput[3][i];
									_out_[0] = stbi__blinn_8x8(coutput[0][i], m);
									_out_[1] = stbi__blinn_8x8(coutput[1][i], m);
									_out_[2] = stbi__blinn_8x8(coutput[2][i], m);
									_out_[3] = 255;
									_out_ += n;
								}
							}
							else if (app14_color_transform == 2)
							{
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
								for (i = (uint)0; i < img_x; ++i)
								{
									var m = coutput[3][i];
									_out_[0] = stbi__blinn_8x8((byte)(255 - _out_[0]), m);
									_out_[1] = stbi__blinn_8x8((byte)(255 - _out_[1]), m);
									_out_[2] = stbi__blinn_8x8((byte)(255 - _out_[2]), m);
									_out_ += n;
								}
							}
							else
							{
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
							}
						}
						else
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								_out_[0] = _out_[1] = _out_[2] = y[i];
								_out_[3] = 255;
								_out_ += n;
							}
						}
					}
					else
					{
						if (is_rgb != 0)
						{
							if (n == 1)
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_.Value =
										Conversion.stbi__compute_y(coutput[0][i], coutput[1][i], coutput[2][i]);
									_out_++;
								}
							else
								for (i = (uint)0; i < img_x; ++i, _out_ += 2)
								{
									_out_[0] = Conversion.stbi__compute_y(coutput[0][i], coutput[1][i], coutput[2][i]);
									_out_[1] = 255;
								}
						}
						else if (img_n == 4 && app14_color_transform == 0)
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								var m = coutput[3][i];
								var r = stbi__blinn_8x8(coutput[0][i], m);
								var g = stbi__blinn_8x8(coutput[1][i], m);
								var b = stbi__blinn_8x8(coutput[2][i], m);
								_out_[0] = Conversion.stbi__compute_y(r, g, b);
								_out_[1] = 255;
								_out_ += n;
							}
						}
						else if (img_n == 4 && app14_color_transform == 2)
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								_out_[0] = stbi__blinn_8x8((byte)(255 - coutput[0][i]), coutput[3][i]);
								_out_[1] = 255;
								_out_ += n;
							}
						}
						else
						{
							var y = coutput[0];
							if (n == 1)
								for (i = (uint)0; i < img_x; ++i)
									_out_[i] = y[i];
							else
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_.Value = y[i];
									_out_++;
									_out_.Value = 255;
									_out_++;
								}
						}
					}
				}

				stbi__cleanup_jpeg();
				out_x = img_x;
				out_y = img_y;
				comp = img_n >= 3 ? 3 : 1;
				return output;
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			stbi__setup_jpeg();

			int x, y, comp;
			var req_comp = requiredComponents == null ? 0 : (int)requiredComponents.Value;
			var result = load_jpeg_image(out x, out y, out comp, req_comp);

			return new ImageResult
			{
				Width = x,
				Height = y,
				SourceComponents = (ColorComponents)comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)comp,
				BitsPerChannel = 8,
				Data = result
			};
		}

		public static bool Test(Stream stream)
		{
			var decoder = new JpgDecoder(stream);
			decoder.stbi__setup_jpeg();
			var r = decoder.stbi__decode_jpeg_header(STBI__SCAN_type);
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new JpgDecoder(stream);

			var r = decoder.stbi__decode_jpeg_header(STBI__SCAN_header);
			stream.Rewind();
			if (!r) return null;

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = decoder.img_n >= 3 ? ColorComponents.RedGreenBlue : ColorComponents.Grey,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new JpgDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
namespace StbImageSharp.Utility
{
	internal static class MathExtensions
	{
		public static int stbi__bitreverse16(int n)
		{
			n = (int)(((n & 0xAAAA) >> 1) | ((n & 0x5555) << 1));
			n = (int)(((n & 0xCCCC) >> 2) | ((n & 0x3333) << 2));
			n = (int)(((n & 0xF0F0) >> 4) | ((n & 0x0F0F) << 4));
			n = (int)(((n & 0xFF00) >> 8) | ((n & 0x00FF) << 8));
			return (int)(n);
		}

		public static int stbi__bit_reverse(int v, int bits)
		{
			return (int)(stbi__bitreverse16((int)(v)) >> (16 - bits));
		}

		public static uint _lrotl(uint x, int y)
		{
			return (x << y) | (x >> (32 - y));
		}

		public static int ToReqComp(this ColorComponents? requiredComponents)
		{
			return requiredComponents != null ? (int)requiredComponents.Value : 0;
		}
	}
}





namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class PngDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct stbi__pngchunk
		{
			public uint length;
			public uint type;
		}

		private const int STBI__F_none = 0;
		private const int STBI__F_sub = 1;
		private const int STBI__F_up = 2;
		private const int STBI__F_avg = 3;
		private const int STBI__F_paeth = 4;
		private const int STBI__F_avg_first = 5;
		private const int STBI__F_paeth_first = 6;

		private static readonly byte[] first_row_filter =
			{STBI__F_none, STBI__F_sub, STBI__F_none, STBI__F_avg_first, STBI__F_paeth_first};

		private static readonly byte[] stbi__depth_scale_table = { 0, 0xff, 0x55, 0, 0x11, 0, 0, 0, 0x01 };
		private static readonly byte[] png_sig = { 137, 80, 78, 71, 13, 10, 26, 10 };

		protected int img_out_n;

		private int stbi__unpremultiply_on_load;

		private int stbi__de_iphone_flag;

		private byte[] idata;
		private byte[] expanded;
		private byte[] _out_;
		private int depth;

		private PngDecoder(Stream stream) : base(stream)
		{
		}

		private stbi__pngchunk stbi__get_chunk_header()
		{
			var c = new stbi__pngchunk();
			c.length = stbi__get32be();
			c.type = stbi__get32be();
			return c;
		}

		private static bool stbi__check_png_header(Stream input)
		{
			var i = 0;
			for (i = 0; i < 8; ++i)
				if (input.ReadByte() != png_sig[i])
					return false;

			return true;
		}

		private static int stbi__paeth(int a, int b, int c)
		{
			var p = a + b - c;
			var pa = Math.Abs(p - a);
			var pb = Math.Abs(p - b);
			var pc = Math.Abs(p - c);
			if (pa <= pb && pa <= pc)
				return a;
			if (pb <= pc)
				return b;
			return c;
		}

		private int stbi__create_png_image_raw(FakePtr<byte> raw, uint raw_len, int out_n, uint x, uint y, int depth,
			int color)
		{
			var bytes = depth == 16 ? 2 : 1;
			uint i = 0;
			uint j = 0;
			var stride = (uint)(x * out_n * bytes);
			uint img_len = 0;
			uint img_width_bytes = 0;
			var k = 0;
			var output_bytes = out_n * bytes;
			var filter_bytes = img_n * bytes;
			var width = (int)x;
			_out_ = new byte[x * y * output_bytes];
			img_width_bytes = (uint)((img_n * x * depth + 7) >> 3);
			img_len = (img_width_bytes + 1) * y;
			if (raw_len < img_len)
				stbi__err("not enough pixels");
			var ptr = new FakePtr<byte>(_out_);
			for (j = (uint)0; j < y; ++j)
			{
				var cur = ptr + stride * j;
				FakePtr<byte> prior;
				var filter = (int)raw.Value;
				raw++;
				if (filter > 4)
					stbi__err("invalid filter");
				if (depth < 8)
				{
					cur += x * out_n - img_width_bytes;
					filter_bytes = 1;
					width = (int)img_width_bytes;
				}

				prior = cur - stride;
				if (j == 0)
					filter = first_row_filter[filter];
				for (k = 0; k < filter_bytes; ++k)
					switch (filter)
					{
						case STBI__F_none:
							cur[k] = raw[k];
							break;
						case STBI__F_sub:
							cur[k] = raw[k];
							break;
						case STBI__F_up:
							cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							cur[k] = (byte)((raw[k] + (prior[k] >> 1)) & 255);
							break;
						case STBI__F_paeth:
							cur[k] = (byte)((raw[k] + stbi__paeth(0, prior[k], 0)) & 255);
							break;
						case STBI__F_avg_first:
							cur[k] = raw[k];
							break;
						case STBI__F_paeth_first:
							cur[k] = raw[k];
							break;
					}

				if (depth == 8)
				{
					if (img_n != out_n)
						cur[img_n] = 255;
					raw += img_n;
					cur += out_n;
					prior += out_n;
				}
				else if (depth == 16)
				{
					if (img_n != out_n)
					{
						cur[filter_bytes] = 255;
						cur[filter_bytes + 1] = 255;
					}

					raw += filter_bytes;
					cur += output_bytes;
					prior += output_bytes;
				}
				else
				{
					raw += 1;
					cur += 1;
					prior += 1;
				}

				if (depth < 8 || img_n == out_n)
				{
					var nk = (width - 1) * filter_bytes;
					switch (filter)
					{
						case STBI__F_none:
							cur.memcpy(raw, nk);
							break;
						case STBI__F_sub:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + cur[k - filter_bytes]) & 255);
							break;
						case STBI__F_up:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + ((prior[k] + cur[k - filter_bytes]) >> 1)) & 255);
							break;
						case STBI__F_paeth:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - filter_bytes], prior[k],
													  prior[k - filter_bytes])) & 255);
							break;
						case STBI__F_avg_first:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + (cur[k - filter_bytes] >> 1)) & 255);
							break;
						case STBI__F_paeth_first:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - filter_bytes], 0, 0)) & 255);
							break;
					}

					raw += nk;
				}
				else
				{
					switch (filter)
					{
						case STBI__F_none:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = raw[k];
							break;
						case STBI__F_sub:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + cur[k - output_bytes]) & 255);
							break;
						case STBI__F_up:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + ((prior[k] + cur[k - output_bytes]) >> 1)) & 255);
							break;
						case STBI__F_paeth:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - output_bytes], prior[k],
														  prior[k - output_bytes])) & 255);
							break;
						case STBI__F_avg_first:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + (cur[k - output_bytes] >> 1)) & 255);
							break;
						case STBI__F_paeth_first:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - output_bytes], 0, 0)) & 255);
							break;
					}

					if (depth == 16)
					{
						cur = ptr + stride * j;
						for (i = (uint)0; i < x; ++i, cur += output_bytes) cur[filter_bytes + 1] = 255;
					}
				}
			}

			if (depth < 8)
				for (j = (uint)0; j < y; ++j)
				{
					var cur = ptr + stride * j;
					var _in_ = ptr + stride * j + x * out_n - img_width_bytes;
					var scale = (byte)(color == 0 ? stbi__depth_scale_table[depth] : 1);
					if (depth == 4)
					{
						for (k = (int)(x * img_n); k >= 2; k -= 2, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 4)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x0f)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 4)));
					}
					else if (depth == 2)
					{
						for (k = (int)(x * img_n); k >= 4; k -= 4, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 6)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x03)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x03)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x03)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 6)));
						if (k > 1)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x03)));
						if (k > 2)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x03)));
					}
					else if (depth == 1)
					{
						for (k = (int)(x * img_n); k >= 8; k -= 8, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 7)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 6) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 5) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 3) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 1) & 0x01)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x01)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 7)));
						if (k > 1)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 6) & 0x01)));
						if (k > 2)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 5) & 0x01)));
						if (k > 3)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x01)));
						if (k > 4)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 3) & 0x01)));
						if (k > 5)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x01)));
						if (k > 6)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 1) & 0x01)));
					}

					if (img_n != out_n)
					{
						var q = 0;
						cur = ptr + stride * j;
						if (img_n == 1)
							for (q = (int)(x - 1); q >= 0; --q)
							{
								cur[q * 2 + 1] = 255;
								cur[q * 2 + 0] = cur[q];
							}
						else
							for (q = (int)(x - 1); q >= 0; --q)
							{
								cur[q * 4 + 3] = 255;
								cur[q * 4 + 2] = cur[q * 3 + 2];
								cur[q * 4 + 1] = cur[q * 3 + 1];
								cur[q * 4 + 0] = cur[q * 3 + 0];
							}
					}
				}
			else if (depth == 16)
				throw new NotImplementedException();
			/*				FakePtr<byte> cur = ptr;
							ushort* cur16 = (ushort*)(cur);
							for (i = (uint)(0); (i) < (x * y * out_n); ++i, cur16++, cur += 2)
							{
								*cur16 = (ushort)((cur[0] << 8) | cur[1]);
							}*/

			return 1;
		}

		private int stbi__create_png_image(FakePtr<byte> image_data, uint image_data_len, int out_n, int depth,
			int color, int interlaced)
		{
			var bytes = depth == 16 ? 2 : 1;
			var out_bytes = out_n * bytes;
			var p = 0;
			if (interlaced == 0)
				return stbi__create_png_image_raw(image_data, image_data_len, out_n, (uint)img_x, (uint)img_y, depth,
					color);
			var final = new byte[img_x * img_y * out_bytes];
			var xorig = new int[7];
			var yorig = new int[7];
			var xspc = new int[7];
			var yspc = new int[7];

			for (p = 0; p < 7; ++p)
			{
				xorig[0] = 0;
				xorig[1] = 4;
				xorig[2] = 0;
				xorig[3] = 2;
				xorig[4] = 0;
				xorig[5] = 1;
				xorig[6] = 0;

				yorig[0] = 0;
				yorig[1] = 0;
				yorig[2] = 4;
				yorig[3] = 0;
				yorig[4] = 2;
				yorig[5] = 0;
				yorig[6] = 1;

				xspc[0] = 8;
				xspc[1] = 8;
				xspc[2] = 4;
				xspc[3] = 4;
				xspc[4] = 2;
				xspc[5] = 2;
				xspc[6] = 1;

				yspc[0] = 8;
				yspc[1] = 8;
				yspc[2] = 8;
				yspc[3] = 4;
				yspc[4] = 4;
				yspc[5] = 2;
				yspc[6] = 2;
				var i = 0;
				var j = 0;
				var x = 0;
				var y = 0;
				x = (img_x - xorig[p] + xspc[p] - 1) / xspc[p];
				y = (img_y - yorig[p] + yspc[p] - 1) / yspc[p];
				if (x != 0 && y != 0)
				{
					var img_len = (uint)((((img_n * x * depth + 7) >> 3) + 1) * y);
					if (stbi__create_png_image_raw(image_data, image_data_len, out_n, (uint)x, (uint)y, depth,
							color) == 0) return 0;

					var finalPtr = new FakePtr<byte>(final);
					var outPtr = new FakePtr<byte>(_out_);
					for (j = 0; j < y; ++j)
						for (i = 0; i < x; ++i)
						{
							var out_y = j * yspc[p] + yorig[p];
							var out_x = i * xspc[p] + xorig[p];
							(finalPtr + out_y * img_x * out_bytes + out_x * out_bytes).memcpy(
								outPtr + (j * x + i) * out_bytes,
								out_bytes);
						}

					image_data += img_len;
					image_data_len -= img_len;
				}
			}

			_out_ = final;
			return 1;
		}

		private int stbi__compute_transparency(byte[] tc, int out_n)
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var p = new FakePtr<byte>(_out_);
			if (out_n == 2)
				for (i = (uint)0; i < pixel_count; ++i)
				{
					p[1] = (byte)(p[0] == tc[0] ? 0 : 255);
					p += 2;
				}
			else
				for (i = (uint)0; i < pixel_count; ++i)
				{
					if (p[0] == tc[0] && p[1] == tc[1] && p[2] == tc[2])
						p[3] = 0;
					p += 4;
				}

			return 1;
		}

		private int stbi__compute_transparency16(ushort[] tc, int out_n)
		{
			throw new NotImplementedException();

			/*			uint i = 0;
						uint pixel_count = (uint)(img_x * img_y);
						FakePtr<ushort> p = new FakePtr<ushort>(_out_);
						if ((out_n) == (2))
						{
							for (i = (uint)(0); (i) < (pixel_count); ++i)
							{
								p[1] = (ushort)((p[0]) == (tc[0]) ? 0 : 65535);
								p += 2;
							}
						}
						else
						{
							for (i = (uint)(0); (i) < (pixel_count); ++i)
							{
								if ((((p[0]) == (tc[0])) && ((p[1]) == (tc[1]))) && ((p[2]) == (tc[2])))
									p[3] = (ushort)(0);
								p += 4;
							}
						}

						return (int)(1);*/
		}

		private int stbi__expand_png_palette(byte[] palette, int len, int pal_img_n)
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var orig = _out_;
			_out_ = new byte[pixel_count * pal_img_n];
			var p = new FakePtr<byte>(_out_);
			if (pal_img_n == 3)
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var n = orig[i] * 4;
					p[0] = palette[n];
					p[1] = palette[n + 1];
					p[2] = palette[n + 2];
					p += 3;
				}
			else
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var n = orig[i] * 4;
					p[0] = palette[n];
					p[1] = palette[n + 1];
					p[2] = palette[n + 2];
					p[3] = palette[n + 3];
					p += 4;
				}

			return 1;
		}

		private void stbi_set_unpremultiply_on_load(int flag_true_if_should_unpremultiply)
		{
			stbi__unpremultiply_on_load = flag_true_if_should_unpremultiply;
		}

		private void stbi_convert_iphone_png_to_rgb(int flag_true_if_should_convert)
		{
			stbi__de_iphone_flag = flag_true_if_should_convert;
		}

		private void stbi__de_iphone()
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var p = new FakePtr<byte>(_out_);
			if (img_out_n == 3)
			{
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var t = p[0];
					p[0] = p[2];
					p[2] = t;
					p += 3;
				}
			}
			else
			{
				if (stbi__unpremultiply_on_load != 0)
					for (i = (uint)0; i < pixel_count; ++i)
					{
						var a = p[3];
						var t = p[0];
						if (a != 0)
						{
							var half = (byte)(a / 2);
							p[0] = (byte)((p[2] * 255 + half) / a);
							p[1] = (byte)((p[1] * 255 + half) / a);
							p[2] = (byte)((t * 255 + half) / a);
						}
						else
						{
							p[0] = p[2];
							p[2] = t;
						}

						p += 4;
					}
				else
					for (i = (uint)0; i < pixel_count; ++i)
					{
						var t = p[0];
						p[0] = p[2];
						p[2] = t;
						p += 4;
					}
			}
		}

		private int stbi__parse_png_file(int scan, int req_comp)
		{
			var palette = new byte[1024];
			var pal_img_n = (byte)0;
			var has_trans = (byte)0;
			var tc = new byte[3];
			tc[0] = 0;

			var tc16 = new ushort[3];
			var ioff = 0;
			var idata_limit = 0;
			uint i = 0;
			var pal_len = (uint)0;
			var first = 1;
			var k = 0;
			var interlace = 0;
			var color = 0;
			var is_iphone = 0;
			expanded = null;
			idata = null;
			_out_ = null;
			if (!stbi__check_png_header(Stream))
				return 0;
			if (scan == STBI__SCAN_type)
				return 1;
			for (; ; )
			{
				var c = stbi__get_chunk_header();
				switch (c.type)
				{
					case ((uint)'C' << 24) + ((uint)'g' << 16) + ((uint)'B' << 8) + 'I':
						is_iphone = 1;
						stbi__skip((int)c.length);
						break;
					case ((uint)'I' << 24) + ((uint)'H' << 16) + ((uint)'D' << 8) + 'R':
					{
						var comp = 0;
						var filter = 0;
						if (first == 0)
							stbi__err("multiple IHDR");
						first = 0;
						if (c.length != 13)
							stbi__err("bad IHDR len");
						img_x = (int)stbi__get32be();
						if (img_x > 1 << 24)
							stbi__err("too large");
						img_y = (int)stbi__get32be();
						if (img_y > 1 << 24)
							stbi__err("too large");
						depth = stbi__get8();
						if (depth != 1 && depth != 2 && depth != 4 && depth != 8 && depth != 16)
							stbi__err("1/2/4/8/16-bit only");
						color = stbi__get8();
						if (color > 6)
							stbi__err("bad ctype");
						if (color == 3 && depth == 16)
							stbi__err("bad ctype");
						if (color == 3)
							pal_img_n = 3;
						else if ((color & 1) != 0)
							stbi__err("bad ctype");
						comp = stbi__get8();
						if (comp != 0)
							stbi__err("bad comp method");
						filter = stbi__get8();
						if (filter != 0)
							stbi__err("bad filter method");
						interlace = stbi__get8();
						if (interlace > 1)
							stbi__err("bad interlace method");
						if (img_x == 0 || img_y == 0)
							stbi__err("0-pixel image");
						if (pal_img_n == 0)
						{
							img_n = ((color & 2) != 0 ? 3 : 1) + ((color & 4) != 0 ? 1 : 0);
							if ((1 << 30) / img_x / img_n < img_y)
								stbi__err("too large");
							if (scan == STBI__SCAN_header)
								return 1;
						}
						else
						{
							img_n = 1;
							if ((1 << 30) / img_x / 4 < img_y)
								stbi__err("too large");
						}

						break;
					}
					case ((uint)'P' << 24) + ((uint)'L' << 16) + ((uint)'T' << 8) + 'E':
					{
						if (first != 0)
							stbi__err("first not IHDR");
						if (c.length > 256 * 3)
							stbi__err("invalid PLTE");
						pal_len = c.length / 3;
						if (pal_len * 3 != c.length)
							stbi__err("invalid PLTE");
						for (i = (uint)0; i < pal_len; ++i)
						{
							palette[i * 4 + 0] = stbi__get8();
							palette[i * 4 + 1] = stbi__get8();
							palette[i * 4 + 2] = stbi__get8();
							palette[i * 4 + 3] = 255;
						}

						break;
					}
					case ((uint)'t' << 24) + ((uint)'R' << 16) + ((uint)'N' << 8) + 'S':
					{
						if (first != 0)
							stbi__err("first not IHDR");
						if (idata != null)
							stbi__err("tRNS after IDAT");
						if (pal_img_n != 0)
						{
							if (scan == STBI__SCAN_header)
							{
								img_n = 4;
								return 1;
							}

							if (pal_len == 0)
								stbi__err("tRNS before PLTE");
							if (c.length > pal_len)
								stbi__err("bad tRNS len");
							pal_img_n = 4;
							for (i = (uint)0; i < c.length; ++i) palette[i * 4 + 3] = stbi__get8();
						}
						else
						{
							if ((img_n & 1) == 0)
								stbi__err("tRNS with alpha");
							if (c.length != (uint)img_n * 2)
								stbi__err("bad tRNS len");
							has_trans = 1;
							if (depth == 16)
								for (k = 0; k < img_n; ++k)
									tc16[k] = (ushort)stbi__get16be();
							else
								for (k = 0; k < img_n; ++k)
									tc[k] = (byte)((byte)(stbi__get16be() & 255) * stbi__depth_scale_table[depth]);
						}

						break;
					}
					case ((uint)'I' << 24) + ((uint)'D' << 16) + ((uint)'A' << 8) + 'T':
					{
						if (first != 0)
							stbi__err("first not IHDR");
						if (pal_img_n != 0 && pal_len == 0)
							stbi__err("no PLTE");
						if (scan == STBI__SCAN_header)
						{
							img_n = pal_img_n;
							return 1;
						}

						if ((int)(ioff + c.length) < ioff)
							return 0;
						if (ioff + c.length > idata_limit)
						{
							var idata_limit_old = (uint)idata_limit;
							if (idata_limit == 0)
								idata_limit = (int)(c.length > 4096 ? c.length : 4096);
							while (ioff + c.length > idata_limit) idata_limit *= 2;

							Array.Resize(ref idata, idata_limit);
						}

						if (!stbi__getn(idata, ioff, (int)c.length))
							stbi__err("outofdata");
						ioff += (int)c.length;
						break;
					}
					case ((uint)'I' << 24) + ((uint)'E' << 16) + ((uint)'N' << 8) + 'D':
					{
						var raw_len = 0;
						uint bpl = 0;
						if (first != 0)
							stbi__err("first not IHDR");
						if (scan != STBI__SCAN_load)
							return 1;
						if (idata == null)
							stbi__err("no IDAT");
						bpl = (uint)((img_x * depth + 7) / 8);
						raw_len = (int)(bpl * img_y * img_n + img_y);
						expanded = ZLib.stbi_zlib_decode_malloc_guesssize_headerflag(idata, ioff, raw_len, out raw_len,
							is_iphone != 0 ? 0 : 1);
						if (expanded == null)
							return 0;
						idata = null;
						if (req_comp == img_n + 1 && req_comp != 3 && pal_img_n == 0 || has_trans != 0)
							img_out_n = img_n + 1;
						else
							img_out_n = img_n;
						if (stbi__create_png_image(new FakePtr<byte>(expanded), (uint)raw_len, img_out_n, depth, color,
								interlace) == 0)
							return 0;
						if (has_trans != 0)
						{
							if (depth == 16)
							{
								if (stbi__compute_transparency16(tc16, img_out_n) == 0)
									return 0;
							}
							else
							{
								if (stbi__compute_transparency(tc, img_out_n) == 0)
									return 0;
							}
						}

						if (is_iphone != 0 && stbi__de_iphone_flag != 0 && img_out_n > 2)
							stbi__de_iphone();
						if (pal_img_n != 0)
						{
							img_n = pal_img_n;
							img_out_n = pal_img_n;
							if (req_comp >= 3)
								img_out_n = req_comp;
							if (stbi__expand_png_palette(palette, (int)pal_len, img_out_n) == 0)
								return 0;
						}
						else if (has_trans != 0)
						{
							++img_n;
						}

						expanded = null;
						return 1;
					}
					default:
						if (first != 0)
							stbi__err("first not IHDR");
						if ((c.type & (1 << 29)) == 0)
						{
							var invalid_chunk = c.type + " PNG chunk not known";
							stbi__err(invalid_chunk);
						}

						stbi__skip((int)c.length);
						break;
				}

				stbi__get32be();
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			var req_comp = requiredComponents.ToReqComp();
			if (req_comp < 0 || req_comp > 4)
				stbi__err("bad req_comp");

			try
			{
				if (stbi__parse_png_file(STBI__SCAN_load, req_comp) == 0) stbi__err("could not parse png");

				var bits_per_channel = 8;
				if (depth < 8)
					bits_per_channel = 8;
				else
					bits_per_channel = depth;
				var result = _out_;
				_out_ = null;
				if (req_comp != 0 && req_comp != img_out_n)
				{
					if (bits_per_channel == 8)
						result = Conversion.stbi__convert_format(result, img_out_n, req_comp, (uint)img_x,
							(uint)img_y);
					else
						result = Conversion.stbi__convert_format16(result, img_out_n, req_comp, (uint)img_x,
							(uint)img_y);
					img_out_n = req_comp;
				}

				return new ImageResult
				{
					Width = img_x,
					Height = img_y,
					SourceComponents = (ColorComponents)img_n,
					ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)img_n,
					BitsPerChannel = bits_per_channel,
					Data = result
				};
			}
			finally
			{
				_out_ = null;
				expanded = null;
				idata = null;
			}
		}

		public static bool Test(Stream stream)
		{
			var r = stbi__check_png_header(stream);
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new PngDecoder(stream);
			var r = decoder.stbi__parse_png_file(STBI__SCAN_header, 0);
			stream.Rewind();

			if (r == 0) return null;

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = (ColorComponents)decoder.img_n,
				BitsPerChannel = decoder.depth
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new PngDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}




namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class PsdDecoder : Decoder
	{
		private PsdDecoder(Stream stream) : base(stream)
		{
		}

		private int stbi__psd_decode_rle(FakePtr<byte> p, int pixelCount)
		{
			var count = 0;
			var nleft = 0;
			var len = 0;
			count = 0;
			while ((nleft = pixelCount - count) > 0)
			{
				len = stbi__get8();
				if (len == 128)
				{
				}
				else if (len < 128)
				{
					len++;
					if (len > nleft)
						return 0;
					count += len;
					while (len != 0)
					{
						p.Value = stbi__get8();
						p += 4;
						len--;
					}
				}
				else if (len > 128)
				{
					byte val = 0;
					len = 257 - len;
					if (len > nleft)
						return 0;
					val = stbi__get8();
					count += len;
					while (len != 0)
					{
						p.Value = val;
						p += 4;
						len--;
					}
				}
			}

			return 1;
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents, int bpc)
		{
			var pixelCount = 0;
			var channelCount = 0;
			var compression = 0;
			var channel = 0;
			var i = 0;
			var bitdepth = 0;
			var w = 0;
			var h = 0;
			byte[] _out_;
			if (stbi__get32be() != 0x38425053)
				stbi__err("not PSD");
			if (stbi__get16be() != 1)
				stbi__err("wrong version");
			stbi__skip(6);
			channelCount = stbi__get16be();
			if (channelCount < 0 || channelCount > 16)
				stbi__err("wrong channel count");
			h = (int)stbi__get32be();
			w = (int)stbi__get32be();
			bitdepth = stbi__get16be();
			if (bitdepth != 8 && bitdepth != 16)
				stbi__err("unsupported bit depth");
			if (stbi__get16be() != 3)
				stbi__err("wrong color format");
			stbi__skip((int)stbi__get32be());
			stbi__skip((int)stbi__get32be());
			stbi__skip((int)stbi__get32be());
			compression = stbi__get16be();
			if (compression > 1)
				stbi__err("bad compression");

			var bits_per_channel = 8;
			if (compression == 0 && bitdepth == 16 && bpc == 16)
			{
				_out_ = new byte[8 * w * h];
				bits_per_channel = 16;
			}
			else
			{
				_out_ = new byte[4 * w * h];
			}

			pixelCount = w * h;

			var ptr = new FakePtr<byte>(_out_);
			if (compression != 0)
			{
				stbi__skip(h * channelCount * 2);
				for (channel = 0; channel < 4; channel++)
				{
					FakePtr<byte> p;
					p = ptr + channel;
					if (channel >= channelCount)
					{
						for (i = 0; i < pixelCount; i++, p += 4) p.Set((byte)(channel == 3 ? 255 : 0));
					}
					else
					{
						if (stbi__psd_decode_rle(p, pixelCount) == 0) stbi__err("corrupt");
					}
				}
			}
			else
			{
				for (channel = 0; channel < 4; channel++)
					if (channel >= channelCount)
					{
						if (bitdepth == 16 && bpc == 16)
							throw new NotImplementedException();
						/*							ushort* q = ((ushort*)(ptr)) + channel;
													ushort val = (ushort)((channel) == (3) ? 65535 : 0);
													for (i = (int)(0); (i) < (pixelCount); i++, q += 4)
													{
														*q = (ushort)(val);
													}*/

						var p = ptr + channel;
						var val = (byte)(channel == 3 ? 255 : 0);
						for (i = 0; i < pixelCount; i++, p += 4) p.Set(val);
					}
					else
					{
						if (bits_per_channel == 16)
							throw new NotImplementedException();
						/*							ushort* q = ((ushort*)(ptr)) + channel;
													for (i = (int)(0); (i) < (pixelCount); i++, q += 4)
													{
														*q = ((ushort)(stbi__get16be()));
													}*/

						var p = ptr + channel;
						if (bitdepth == 16)
							for (i = 0; i < pixelCount; i++, p += 4)
								p.Set((byte)(stbi__get16be() >> 8));
						else
							for (i = 0; i < pixelCount; i++, p += 4)
								p.Set(stbi__get8());
					}
			}

			if (channelCount >= 4)
			{
				if (bits_per_channel == 16)
					throw new NotImplementedException();
				/*					for (i = (int)(0); (i) < (w * h); ++i)
									{
										ushort* pixel = (ushort*)(ptr) + 4 * i;
										if ((pixel[3] != 0) && (pixel[3] != 65535))
										{
											float a = (float)(pixel[3] / 65535.0f);
											float ra = (float)(1.0f / a);
											float inv_a = (float)(65535.0f * (1 - ra));
											pixel[0] = ((ushort)(pixel[0] * ra + inv_a));
											pixel[1] = ((ushort)(pixel[1] * ra + inv_a));
											pixel[2] = ((ushort)(pixel[2] * ra + inv_a));
										}
									}*/
				for (i = 0; i < w * h; ++i)
				{
					var pixel = ptr + 4 * i;
					if (pixel[3] != 0 && pixel[3] != 255)
					{
						var a = pixel[3] / 255.0f;
						var ra = 1.0f / a;
						var inv_a = 255.0f * (1 - ra);
						pixel[0] = (byte)(pixel[0] * ra + inv_a);
						pixel[1] = (byte)(pixel[1] * ra + inv_a);
						pixel[2] = (byte)(pixel[2] * ra + inv_a);
					}
				}
			}

			var req_comp = requiredComponents.ToReqComp();
			if (req_comp != 0 && req_comp != 4)
			{
				if (bits_per_channel == 16)
					_out_ = Conversion.stbi__convert_format16(_out_, 4, req_comp, (uint)w, (uint)h);
				else
					_out_ = Conversion.stbi__convert_format(_out_, 4, req_comp, (uint)w, (uint)h);
			}

			return new ImageResult
			{
				Width = w,
				Height = h,
				SourceComponents = ColorComponents.RedGreenBlueAlpha,
				ColorComponents = requiredComponents != null
					? requiredComponents.Value
					: ColorComponents.RedGreenBlueAlpha,
				BitsPerChannel = bits_per_channel,
				Data = _out_
			};
		}

		public static bool Test(Stream stream)
		{
			var r = stream.stbi__get32be() == 0x38425053;
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			try
			{
				if (stream.stbi__get32be() != 0x38425053) return null;

				if (stream.stbi__get16be() != 1) return null;

				stream.stbi__skip(6);
				var channelCount = stream.stbi__get16be();
				if (channelCount < 0 || channelCount > 16) return null;

				var height = (int)stream.stbi__get32be();
				var width = (int)stream.stbi__get32be();
				var depth = stream.stbi__get16be();
				if (depth != 8 && depth != 16) return null;

				if (stream.stbi__get16be() != 3) return null;

				return new ImageInfo
				{
					Width = width,
					Height = height,
					ColorComponents = ColorComponents.RedGreenBlueAlpha,
					BitsPerChannel = depth
				};
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null, int bpc = 8)
		{
			var decoder = new PsdDecoder(stream);
			return decoder.InternalDecode(requiredComponents, bpc);
		}
	}
}



namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class TgaDecoder : Decoder
	{
		private TgaDecoder(Stream stream) : base(stream)
		{
		}

		private static int stbi__tga_get_comp(int bits_per_pixel, int is_grey, out int is_rgb16)
		{
			is_rgb16 = 0;
			switch (bits_per_pixel)
			{
				case 8:
					return 1;
				case 15:
				case 16:
					if (bits_per_pixel == 16 && is_grey != 0)
						return 2;
					is_rgb16 = 1;
					return 3;
				case 24:
				case 32:
					return bits_per_pixel / 8;
				default:
					return 0;
			}
		}

		private void stbi__tga_read_rgb16(FakePtr<byte> _out_)
		{
			var px = (ushort)stbi__get16le();
			var fiveBitMask = (ushort)31;
			var r = (px >> 10) & fiveBitMask;
			var g = (px >> 5) & fiveBitMask;
			var b = px & fiveBitMask;
			_out_[0] = (byte)(r * 255 / 31);
			_out_[1] = (byte)(g * 255 / 31);
			_out_[2] = (byte)(b * 255 / 31);
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			var tga_offset = (int)stbi__get8();
			var tga_indexed = (int)stbi__get8();
			var tga_image_type = (int)stbi__get8();
			var tga_is_RLE = 0;
			var tga_palette_start = stbi__get16le();
			var tga_palette_len = stbi__get16le();
			var tga_palette_bits = (int)stbi__get8();
			var tga_x_origin = stbi__get16le();
			var tga_y_origin = stbi__get16le();
			var tga_width = stbi__get16le();
			var tga_height = stbi__get16le();
			var tga_bits_per_pixel = (int)stbi__get8();
			var tga_comp = 0;
			var tga_rgb16 = 0;
			var tga_inverted = (int)stbi__get8();
			byte[] tga_data;
			byte[] tga_palette = null;
			var i = 0;
			var j = 0;
			var raw_data = new byte[4];
			raw_data[0] = 0;

			var RLE_count = 0;
			var RLE_repeating = 0;
			var read_next_pixel = 1;
			if (tga_image_type >= 8)
			{
				tga_image_type -= 8;
				tga_is_RLE = 1;
			}

			tga_inverted = 1 - ((tga_inverted >> 5) & 1);
			if (tga_indexed != 0)
				tga_comp = stbi__tga_get_comp(tga_palette_bits, 0, out tga_rgb16);
			else
				tga_comp = stbi__tga_get_comp(tga_bits_per_pixel, tga_image_type == 3 ? 1 : 0, out tga_rgb16);
			if (tga_comp == 0)
				stbi__err("bad format");

			tga_data = new byte[tga_width * tga_height * tga_comp];
			stbi__skip(tga_offset);
			if (tga_indexed == 0 && tga_is_RLE == 0 && tga_rgb16 == 0)
			{
				for (i = 0; i < tga_height; ++i)
				{
					var row = tga_inverted != 0 ? tga_height - i - 1 : i;
					stbi__getn(tga_data, row * tga_width * tga_comp, tga_width * tga_comp);
				}
			}
			else
			{
				if (tga_indexed != 0)
				{
					stbi__skip(tga_palette_start);
					tga_palette = new byte[tga_palette_len * tga_comp];
					if (tga_rgb16 != 0)
					{
						var pal_entry = new FakePtr<byte>(tga_palette);
						for (i = 0; i < tga_palette_len; ++i)
						{
							stbi__tga_read_rgb16(pal_entry);
							pal_entry += tga_comp;
						}
					}
					else if (!stbi__getn(tga_palette, 0, tga_palette_len * tga_comp))
					{
						stbi__err("bad palette");
					}
				}

				for (i = 0; i < tga_width * tga_height; ++i)
				{
					if (tga_is_RLE != 0)
					{
						if (RLE_count == 0)
						{
							var RLE_cmd = (int)stbi__get8();
							RLE_count = 1 + (RLE_cmd & 127);
							RLE_repeating = RLE_cmd >> 7;
							read_next_pixel = 1;
						}
						else if (RLE_repeating == 0)
						{
							read_next_pixel = 1;
						}
					}
					else
					{
						read_next_pixel = 1;
					}

					if (read_next_pixel != 0)
					{
						if (tga_indexed != 0)
						{
							var pal_idx = tga_bits_per_pixel == 8 ? stbi__get8() : stbi__get16le();
							if (pal_idx >= tga_palette_len) pal_idx = 0;
							pal_idx *= tga_comp;
							for (j = 0; j < tga_comp; ++j) raw_data[j] = tga_palette[pal_idx + j];
						}
						else if (tga_rgb16 != 0)
						{
							stbi__tga_read_rgb16(new FakePtr<byte>(raw_data));
						}
						else
						{
							for (j = 0; j < tga_comp; ++j) raw_data[j] = stbi__get8();
						}

						read_next_pixel = 0;
					}

					for (j = 0; j < tga_comp; ++j) tga_data[i * tga_comp + j] = raw_data[j];
					--RLE_count;
				}

				if (tga_inverted != 0)
					for (j = 0; j * 2 < tga_height; ++j)
					{
						var index1 = j * tga_width * tga_comp;
						var index2 = (tga_height - 1 - j) * tga_width * tga_comp;
						for (i = tga_width * tga_comp; i > 0; --i)
						{
							var temp = tga_data[index1];
							tga_data[index1] = tga_data[index2];
							tga_data[index2] = temp;
							++index1;
							++index2;
						}
					}
			}

			if (tga_comp >= 3 && tga_rgb16 == 0)
			{
				var tga_pixel = new FakePtr<byte>(tga_data);
				for (i = 0; i < tga_width * tga_height; ++i)
				{
					var temp = tga_pixel[0];
					tga_pixel[0] = tga_pixel[2];
					tga_pixel[2] = temp;
					tga_pixel += tga_comp;
				}
			}

			var req_comp = requiredComponents.ToReqComp();
			if (req_comp != 0 && req_comp != tga_comp)
				tga_data = Conversion.stbi__convert_format(tga_data, tga_comp, req_comp, (uint)tga_width,
					(uint)tga_height);
			tga_palette_start = tga_palette_len = tga_palette_bits = tga_x_origin = tga_y_origin = 0;

			return new ImageResult
			{
				Width = tga_width,
				Height = tga_height,
				SourceComponents = (ColorComponents)tga_comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)tga_comp,
				BitsPerChannel = 8,
				Data = tga_data
			};
		}

		public static bool Test(Stream stream)
		{
			try
			{
				stream.stbi__get8();
				var tga_color_type = (int)stream.stbi__get8();
				if (tga_color_type > 1)
					return false;
				var sz = (int)stream.stbi__get8();
				if (tga_color_type == 1)
				{
					if (sz != 1 && sz != 9)
						return false;
					stream.stbi__skip(4);
					sz = stream.stbi__get8();
					if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32)
						return false;
					stream.stbi__skip(4);
				}
				else
				{
					if (sz != 2 && sz != 3 && sz != 10 && sz != 11)
						return false;
					stream.stbi__skip(9);
				}

				if (stream.stbi__get16le() < 1)
					return false;
				if (stream.stbi__get16le() < 1)
					return false;
				sz = stream.stbi__get8();
				if (tga_color_type == 1 && sz != 8 && sz != 16)
					return false;
				if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32)
					return false;

				return true;
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageInfo? Info(Stream stream)
		{
			try
			{
				var tga_w = 0;
				var tga_h = 0;
				var tga_comp = 0;
				var tga_image_type = 0;
				var tga_bits_per_pixel = 0;
				var tga_colormap_bpp = 0;
				var sz = 0;
				var tga_colormap_type = 0;
				stream.stbi__get8();
				tga_colormap_type = stream.stbi__get8();
				if (tga_colormap_type > 1) return null;

				tga_image_type = stream.stbi__get8();
				if (tga_colormap_type == 1)
				{
					if (tga_image_type != 1 && tga_image_type != 9) return null;
					stream.stbi__skip(4);
					sz = stream.stbi__get8();
					if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32) return null;
					stream.stbi__skip(4);
					tga_colormap_bpp = sz;
				}
				else
				{
					if (tga_image_type != 2 && tga_image_type != 3 && tga_image_type != 10 && tga_image_type != 11)
						return null;
					stream.stbi__skip(9);
					tga_colormap_bpp = 0;
				}

				tga_w = stream.stbi__get16le();
				if (tga_w < 1) return null;

				tga_h = stream.stbi__get16le();
				if (tga_h < 1) return null;

				tga_bits_per_pixel = stream.stbi__get8();
				stream.stbi__get8();
				int is_rgb16;
				if (tga_colormap_bpp != 0)
				{
					if (tga_bits_per_pixel != 8 && tga_bits_per_pixel != 16) return null;
					tga_comp = stbi__tga_get_comp(tga_colormap_bpp, 0, out is_rgb16);
				}
				else
				{
					tga_comp = stbi__tga_get_comp(tga_bits_per_pixel,
						tga_image_type == 3 || tga_image_type == 11 ? 1 : 0, out is_rgb16);
				}

				if (tga_comp == 0) return null;

				return new ImageInfo
				{
					Width = tga_w,
					Height = tga_h,
					ColorComponents = (ColorComponents)tga_comp,
					BitsPerChannel = tga_bits_per_pixel
				};
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new TgaDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}



namespace StbImageSharp.Decoding
{
	internal class ZLib
	{
		private class stbi__zhuffman
		{
			public readonly ushort[] fast = new ushort[1 << 9];
			public readonly ushort[] firstcode = new ushort[16];
			public readonly ushort[] firstsymbol = new ushort[16];
			public readonly int[] maxcode = new int[17];
			public readonly byte[] size = new byte[288];
			public readonly ushort[] value = new ushort[288];
		}

		private static readonly int[] stbi__zlength_base =
		{
			3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195,
			227, 258, 0, 0
		};

		private static readonly int[] stbi__zlength_extra =
			{0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0, 0, 0};

		private static readonly int[] stbi__zdist_base =
		{
			1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097,
			6145, 8193, 12289, 16385, 24577, 0, 0
		};

		private static readonly int[] stbi__zdist_extra =
			{0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13};

		private static readonly byte[] stbi__zdefault_length =
		{
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8, 8
		};

		private static readonly byte[] stbi__zdefault_distance =
			{5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5};

		private static readonly byte[] length_dezigzag =
			{16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15};

		private uint code_buffer;
		private int num_bits;
		private readonly stbi__zhuffman z_distance = new stbi__zhuffman();
		private int z_expandable;
		private readonly stbi__zhuffman z_length = new stbi__zhuffman();

		private FakePtr<byte> zbuffer;
		private FakePtr<byte> zbuffer_end;
		private FakePtr<byte> zout;
		private FakePtr<byte> zout_end;
		private byte[] zout_start;

		private byte stbi__zget8()
		{
			if (zbuffer.Offset >= zbuffer_end.Offset)
				return 0;
			return zbuffer.GetAndIncrease();
		}

		private void stbi__fill_bits()
		{
			do
			{
				code_buffer |= (uint)stbi__zget8() << num_bits;
				num_bits += 8;
			} while (num_bits <= 24);
		}

		private uint stbi__zreceive(int n)
		{
			uint k = 0;
			if (num_bits < n)
				stbi__fill_bits();
			k = (uint)(code_buffer & ((1 << n) - 1));
			code_buffer >>= n;
			num_bits -= n;
			return k;
		}

		private int stbi__zhuffman_decode_slowpath(stbi__zhuffman z)
		{
			var b = 0;
			var s = 0;
			var k = 0;
			k = MathExtensions.stbi__bit_reverse((int)code_buffer, 16);
			for (s = 9 + 1; ; ++s)
				if (k < z.maxcode[s])
					break;
			if (s == 16)
				return -1;
			b = (k >> (16 - s)) - z.firstcode[s] + z.firstsymbol[s];
			code_buffer >>= s;
			num_bits -= s;
			return z.value[b];
		}

		private int stbi__zhuffman_decode(stbi__zhuffman z)
		{
			var b = 0;
			var s = 0;
			if (num_bits < 16)
				stbi__fill_bits();
			b = z.fast[code_buffer & ((1 << 9) - 1)];
			if (b != 0)
			{
				s = b >> 9;
				code_buffer >>= s;
				num_bits -= s;
				return b & 511;
			}

			return stbi__zhuffman_decode_slowpath(z);
		}

		private int stbi__zexpand(FakePtr<byte> zout, int n)
		{
			var cur = 0;
			var limit = 0;
			var old_limit = 0;
			this.zout = zout;
			if (z_expandable == 0)
				Decoder.stbi__err("output buffer limit");
			cur = this.zout.Offset;
			limit = old_limit = zout_end.Offset;
			while (cur + n > limit) limit *= 2;

			Array.Resize(ref zout_start, limit);
			this.zout = new FakePtr<byte>(zout_start, cur);
			zout_end = new FakePtr<byte>(zout_start, limit);
			return 1;
		}

		private int stbi__parse_huffman_block()
		{
			var zout = this.zout;
			for (; ; )
			{
				var z = stbi__zhuffman_decode(z_length);
				if (z < 256)
				{
					if (z < 0)
						Decoder.stbi__err("bad huffman code");
					if (zout.Offset >= zout_end.Offset)
					{
						if (stbi__zexpand(zout, 1) == 0)
							return 0;
						zout = this.zout;
					}

					zout.SetAndIncrease((byte)z);
				}
				else
				{
					var len = 0;
					var dist = 0;
					if (z == 256)
					{
						this.zout = zout;
						return 1;
					}

					z -= 257;
					len = stbi__zlength_base[z];
					if (stbi__zlength_extra[z] != 0)
						len += (int)stbi__zreceive(stbi__zlength_extra[z]);
					z = stbi__zhuffman_decode(z_distance);
					if (z < 0)
						Decoder.stbi__err("bad huffman code");
					dist = stbi__zdist_base[z];
					if (stbi__zdist_extra[z] != 0)
						dist += (int)stbi__zreceive(stbi__zdist_extra[z]);
					if (zout.Offset < dist)
						Decoder.stbi__err("bad dist");
					if (zout.Offset + len > zout_end.Offset)
					{
						if (stbi__zexpand(zout, len) == 0)
							return 0;
						zout = this.zout;
					}

					var p = new FakePtr<byte>(zout, -dist);
					if (dist == 1)
					{
						var v = p.Value;
						if (len > 0)
						{
							zout.memset(v, len);
							zout += len;
						}
					}
					else
					{
						if (len != 0)
							do
							{
								zout.SetAndIncrease(p.GetAndIncrease());
							} while (--len != 0);
					}
				}
			}
		}

		private static int stbi__zbuild_huffman(stbi__zhuffman z, FakePtr<byte> sizelist, int num)
		{
			var i = 0;
			var k = 0;
			var code = 0;
			var next_code = new int[16];
			var sizes = new int[17];
			sizes.Clear();
			z.fast.Clear();
			for (i = 0; i < num; ++i) ++sizes[sizelist[i]];
			sizes[0] = 0;
			for (i = 1; i < 16; ++i)
				if (sizes[i] > 1 << i)
					Decoder.stbi__err("bad sizes");
			code = 0;
			for (i = 1; i < 16; ++i)
			{
				next_code[i] = code;
				z.firstcode[i] = (ushort)code;
				z.firstsymbol[i] = (ushort)k;
				code = code + sizes[i];
				if (sizes[i] != 0)
					if (code - 1 >= 1 << i)
						Decoder.stbi__err("bad codelengths");
				z.maxcode[i] = code << (16 - i);
				code <<= 1;
				k += sizes[i];
			}

			z.maxcode[16] = 0x10000;
			for (i = 0; i < num; ++i)
			{
				var s = (int)sizelist[i];
				if (s != 0)
				{
					var c = next_code[s] - z.firstcode[s] + z.firstsymbol[s];
					var fastv = (ushort)((s << 9) | i);
					z.size[c] = (byte)s;
					z.value[c] = (ushort)i;
					if (s <= 9)
					{
						var j = MathExtensions.stbi__bit_reverse(next_code[s], s);
						while (j < 1 << 9)
						{
							z.fast[j] = fastv;
							j += 1 << s;
						}
					}

					++next_code[s];
				}
			}

			return 1;
		}

		private int stbi__compute_huffman_codes()
		{
			var z_codelength = new stbi__zhuffman();
			var lencodes = new byte[286 + 32 + 137];
			var codelength_sizes = new byte[19];
			var i = 0;
			var n = 0;
			var hlit = (int)(stbi__zreceive(5) + 257);
			var hdist = (int)(stbi__zreceive(5) + 1);
			var hclen = (int)(stbi__zreceive(4) + 4);
			var ntot = hlit + hdist;
			codelength_sizes.Clear();
			for (i = 0; i < hclen; ++i)
			{
				var s = (int)stbi__zreceive(3);
				codelength_sizes[length_dezigzag[i]] = (byte)s;
			}

			if (stbi__zbuild_huffman(z_codelength, new FakePtr<byte>(codelength_sizes), 19) == 0)
				return 0;
			n = 0;
			while (n < ntot)
			{
				var c = stbi__zhuffman_decode(z_codelength);
				if (c < 0 || c >= 19)
					Decoder.stbi__err("bad codelengths");
				if (c < 16)
				{
					lencodes[n++] = (byte)c;
				}
				else
				{
					var fill = (byte)0;
					if (c == 16)
					{
						c = (int)(stbi__zreceive(2) + 3);
						if (n == 0)
							Decoder.stbi__err("bad codelengths");
						fill = lencodes[n - 1];
					}
					else if (c == 17)
					{
						c = (int)(stbi__zreceive(3) + 3);
					}
					else
					{
						c = (int)(stbi__zreceive(7) + 11);
					}

					if (ntot - n < c)
						Decoder.stbi__err("bad codelengths");
					lencodes.Set(n, c, fill);
					n += c;
				}
			}

			if (n != ntot)
				Decoder.stbi__err("bad codelengths");
			if (stbi__zbuild_huffman(z_length, new FakePtr<byte>(lencodes), hlit) == 0)
				return 0;
			if (stbi__zbuild_huffman(z_distance, new FakePtr<byte>(lencodes, hlit), hdist) == 0)
				return 0;
			return 1;
		}

		private int stbi__parse_uncompressed_block()
		{
			var header = new byte[4];
			var len = 0;
			var nlen = 0;
			var k = 0;
			if ((num_bits & 7) != 0)
				stbi__zreceive(num_bits & 7);
			k = 0;
			while (num_bits > 0)
			{
				header[k++] = (byte)(code_buffer & 255);
				code_buffer >>= 8;
				num_bits -= 8;
			}

			while (k < 4) header[k++] = stbi__zget8();
			len = header[1] * 256 + header[0];
			nlen = header[3] * 256 + header[2];
			if (nlen != (len ^ 0xffff))
				Decoder.stbi__err("zlib corrupt");
			if (zbuffer.Offset + len > zbuffer_end.Offset)
				Decoder.stbi__err("read past buffer");
			if (zout.Offset + len > zout_end.Offset)
				if (stbi__zexpand(zout, len) == 0)
					return 0;
			for (var i = 0; i < len; i++) zout[i] = zbuffer[i];
			zbuffer += len;
			zout += len;
			return 1;
		}

		private int stbi__parse_zlib_header()
		{
			var cmf = (int)stbi__zget8();
			var cm = cmf & 15;
			var flg = (int)stbi__zget8();
			if ((cmf * 256 + flg) % 31 != 0)
				Decoder.stbi__err("bad zlib header");
			if ((flg & 32) != 0)
				Decoder.stbi__err("no preset dict");
			if (cm != 8)
				Decoder.stbi__err("bad compression");
			return 1;
		}

		private int stbi__parse_zlib(int parse_header)
		{
			var final = 0;
			var type = 0;
			if (parse_header != 0)
				if (stbi__parse_zlib_header() == 0)
					return 0;
			num_bits = 0;
			code_buffer = 0;
			do
			{
				final = (int)stbi__zreceive(1);
				type = (int)stbi__zreceive(2);
				if (type == 0)
				{
					if (stbi__parse_uncompressed_block() == 0)
						return 0;
				}
				else if (type == 3)
				{
					return 0;
				}
				else
				{
					if (type == 1)
					{
						if (stbi__zbuild_huffman(z_length, new FakePtr<byte>(stbi__zdefault_length), 288) == 0)
							return 0;
						if (stbi__zbuild_huffman(z_distance, new FakePtr<byte>(stbi__zdefault_distance), 32) == 0)
							return 0;
					}
					else
					{
						if (stbi__compute_huffman_codes() == 0)
							return 0;
					}

					if (stbi__parse_huffman_block() == 0)
						return 0;
				}
			} while (final == 0);

			return 1;
		}

		private int stbi__do_zlib(byte[] obuf, int olen, int exp, int parse_header)
		{
			zout_start = obuf;
			zout = new FakePtr<byte>(obuf);
			zout_end = new FakePtr<byte>(obuf, olen);
			z_expandable = exp;
			return stbi__parse_zlib(parse_header);
		}

		public static byte[] stbi_zlib_decode_malloc_guesssize_headerflag(byte[] buffer, int len, int initial_size,
			out int outlen, int parse_header)
		{
			outlen = 0;
			var a = new ZLib();
			var p = new byte[initial_size];
			a.zbuffer = new FakePtr<byte>(buffer);
			a.zbuffer_end = new FakePtr<byte>(buffer, +len);
			if (a.stbi__do_zlib(p, initial_size, 1, parse_header) != 0)
			{
				outlen = a.zout.Offset;
				return a.zout_start;
			}

			return null;
		}
	}
}

// ---- generated by tools/gen_stb_bench.py: do not edit ----
namespace SlimCs.Workloads
{
    /// <summary>SafeStbImageSharp: a JPEG and a PNG decoded n times; returns a pixel checksum.</summary>
    public static class StbBench
    {
        public const string Script = @"namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class AnimatedFrameResult : ImageResult
	{
		public int Delay
		{
			get; set;
		}
	}
}

using System;

namespace StbImageSharp.Utility
{
	internal static class ArrayExtensions
	{
		public static void Clear(this Array array)
		{
			Array.Clear(array, 0, array.Length);
		}

		public static void Set<T>(this T[] array, int index, int length, T value)
		{
			for(var i = index; i < index + length; ++i)
			{
				array[i] = value;
			}
		}

		public static void Set<T>(this T[] array, T value)
		{
			array.Set(0, array.Length, value);
		}

		public static void memcpy<T>(this T[] a, FakePtr<T> b, int count) where T: new()
		{
			Array.Copy(b._array, b.Offset, a, 0, count);
		}
	}
}

using System;
using System.IO;
using System.Runtime.InteropServices;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class BmpDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct stbi__bmp_data
		{
			public int bpp;
			public int offset;
			public int hsz;
			public uint mr;
			public uint mg;
			public uint mb;
			public uint ma;
			public uint all_a;
		}

		private static readonly uint[] mul_table = { 0, 0xff, 0x55, 0x49, 0x11, 0x21, 0x41, 0x81, 0x01 };
		private static readonly uint[] shift_table = { 0, 0, 0, 1, 0, 2, 4, 6, 0 };

		private BmpDecoder(Stream stream) : base(stream)
		{
		}

		private static int stbi__high_bit(uint z)
		{
			var n = 0;
			if (z == 0)
				return -1;
			if (z >= 0x10000)
			{
				n += 16;
				z >>= 16;
			}

			if (z >= 0x00100)
			{
				n += 8;
				z >>= 8;
			}

			if (z >= 0x00010)
			{
				n += 4;
				z >>= 4;
			}

			if (z >= 0x00004)
			{
				n += 2;
				z >>= 2;
			}

			if (z >= 0x00002)
			{
				n += 1;
				z >>= 1;
			}

			return n;
		}

		private static int stbi__bitcount(uint a)
		{
			a = (a & 0x55555555) + ((a >> 1) & 0x55555555);
			a = (a & 0x33333333) + ((a >> 2) & 0x33333333);
			a = (a + (a >> 4)) & 0x0f0f0f0f;
			a = a + (a >> 8);
			a = a + (a >> 16);
			return (int)(a & 0xff);
		}

		private static int stbi__shiftsigned(uint v, int shift, int bits)
		{
			if (shift < 0)
				v <<= -shift;
			else
				v >>= shift;
			v >>= 8 - bits;
			return (int)(v * (int)mul_table[bits]) >> (int)shift_table[bits];
		}

		private void stbi__bmp_parse_header(ref stbi__bmp_data info)
		{
			var hsz = 0;
			if (stbi__get8() != 'B' || stbi__get8() != 'M')
				stbi__err(""not BMP"");
			stbi__get32le();
			stbi__get16le();
			stbi__get16le();
			info.offset = (int)stbi__get32le();
			info.hsz = hsz = (int)stbi__get32le();
			info.mr = info.mg = info.mb = info.ma = 0;
			if (hsz != 12 && hsz != 40 && hsz != 56 && hsz != 108 && hsz != 124)
				stbi__err(""unknown BMP"");
			if (hsz == 12)
			{
				img_x = stbi__get16le();
				img_y = stbi__get16le();
			}
			else
			{
				img_x = (int)stbi__get32le();
				img_y = (int)stbi__get32le();
			}

			if (stbi__get16le() != 1)
				stbi__err(""bad BMP"");
			info.bpp = stbi__get16le();
			if (hsz != 12)
			{
				var compress = (int)stbi__get32le();
				if (compress == 1 || compress == 2)
					stbi__err(""BMP RLE"");
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				stbi__get32le();
				if (hsz == 40 || hsz == 56)
				{
					if (hsz == 56)
					{
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
					}

					if (info.bpp == 16 || info.bpp == 32)
					{
						if (compress == 0)
						{
							if (info.bpp == 32)
							{
								info.mr = 0xffu << 16;
								info.mg = 0xffu << 8;
								info.mb = 0xffu << 0;
								info.ma = 0xffu << 24;
								info.all_a = 0;
							}
							else
							{
								info.mr = 31u << 10;
								info.mg = 31u << 5;
								info.mb = 31u << 0;
							}
						}
						else if (compress == 3)
						{
							info.mr = stbi__get32le();
							info.mg = stbi__get32le();
							info.mb = stbi__get32le();
							if (info.mr == info.mg && info.mg == info.mb) stbi__err(""bad BMP"");
						}
						else
						{
							stbi__err(""bad BMP"");
						}
					}
				}
				else
				{
					var i = 0;
					if (hsz != 108 && hsz != 124)
						stbi__err(""bad BMP"");
					info.mr = stbi__get32le();
					info.mg = stbi__get32le();
					info.mb = stbi__get32le();
					info.ma = stbi__get32le();
					stbi__get32le();
					for (i = 0; i < 12; ++i) stbi__get32le();
					if (hsz == 124)
					{
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
						stbi__get32le();
					}
				}
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			byte[] _out_;
			var mr = (uint)0;
			var mg = (uint)0;
			var mb = (uint)0;
			var ma = (uint)0;
			uint all_a = 0;
			var pal = new byte[256 * 4];
			var psize = 0;
			var i = 0;
			var j = 0;
			var width = 0;
			var flip_vertically = 0;
			var pad = 0;
			var target = 0;
			var info = new stbi__bmp_data();
			info.all_a = 255;
			stbi__bmp_parse_header(ref info);
			flip_vertically = img_y > 0 ? 1 : 0;
			img_y = Math.Abs(img_y);
			mr = info.mr;
			mg = info.mg;
			mb = info.mb;
			ma = info.ma;
			all_a = info.all_a;
			if (info.hsz == 12)
			{
				if (info.bpp < 24)
					psize = (info.offset - 14 - 24) / 3;
			}
			else
			{
				if (info.bpp < 16)
					psize = (info.offset - 14 - info.hsz) >> 2;
			}

			img_n = ma != 0 ? 4 : 3;
			if (requiredComponents != null && (int)requiredComponents.Value >= 3)
				target = (int)requiredComponents.Value;
			else
				target = img_n;
			_out_ = new byte[target * img_x * img_y];
			if (info.bpp < 16)
			{
				var z = 0;
				if (psize == 0 || psize > 256) stbi__err(""invalid"");
				for (i = 0; i < psize; ++i)
				{
					pal[i * 4 + 2] = stbi__get8();
					pal[i * 4 + 1] = stbi__get8();
					pal[i * 4 + 0] = stbi__get8();
					if (info.hsz != 12)
						stbi__get8();
					pal[i * 4 + 3] = 255;
				}

				stbi__skip(info.offset - 14 - info.hsz - psize * (info.hsz == 12 ? 3 : 4));
				if (info.bpp == 1)
					width = (img_x + 7) >> 3;
				else if (info.bpp == 4)
					width = (img_x + 1) >> 1;
				else if (info.bpp == 8)
					width = img_x;
				else
					stbi__err(""bad bpp"");
				pad = -width & 3;
				if (info.bpp == 1)
					for (j = 0; j < img_y; ++j)
					{
						var bit_offset = 7;
						var v = (int)stbi__get8();
						for (i = 0; i < img_x; ++i)
						{
							var color = (v >> bit_offset) & 0x1;
							_out_[z++] = pal[color * 4 + 0];
							_out_[z++] = pal[color * 4 + 1];
							_out_[z++] = pal[color * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
							if (i + 1 == img_x)
								break;
							if (--bit_offset < 0)
							{
								bit_offset = 7;
								v = stbi__get8();
							}
						}

						stbi__skip(pad);
					}
				else
					for (j = 0; j < img_y; ++j)
					{
						for (i = 0; i < img_x; i += 2)
						{
							var v = (int)stbi__get8();
							var v2 = 0;
							if (info.bpp == 4)
							{
								v2 = v & 15;
								v >>= 4;
							}

							_out_[z++] = pal[v * 4 + 0];
							_out_[z++] = pal[v * 4 + 1];
							_out_[z++] = pal[v * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
							if (i + 1 == img_x)
								break;
							v = info.bpp == 8 ? stbi__get8() : v2;
							_out_[z++] = pal[v * 4 + 0];
							_out_[z++] = pal[v * 4 + 1];
							_out_[z++] = pal[v * 4 + 2];
							if (target == 4)
								_out_[z++] = 255;
						}

						stbi__skip(pad);
					}
			}
			else
			{
				var rshift = 0;
				var gshift = 0;
				var bshift = 0;
				var ashift = 0;
				var rcount = 0;
				var gcount = 0;
				var bcount = 0;
				var acount = 0;
				var z = 0;
				var easy = 0;
				stbi__skip(info.offset - 14 - info.hsz);
				if (info.bpp == 24)
					width = 3 * img_x;
				else if (info.bpp == 16)
					width = 2 * img_x;
				else
					width = 0;
				pad = -width & 3;
				if (info.bpp == 24)
					easy = 1;
				else if (info.bpp == 32)
					if (mb == 0xff && mg == 0xff00 && mr == 0x00ff0000 && ma == 0xff000000)
						easy = 2;
				if (easy == 0)
				{
					if (mr == 0 || mg == 0 || mb == 0) stbi__err(""bad masks"");
					rshift = stbi__high_bit(mr) - 7;
					rcount = stbi__bitcount(mr);
					gshift = stbi__high_bit(mg) - 7;
					gcount = stbi__bitcount(mg);
					bshift = stbi__high_bit(mb) - 7;
					bcount = stbi__bitcount(mb);
					ashift = stbi__high_bit(ma) - 7;
					acount = stbi__bitcount(ma);
				}

				for (j = 0; j < img_y; ++j)
				{
					if (easy != 0)
					{
						for (i = 0; i < img_x; ++i)
						{
							byte a = 0;
							_out_[z + 2] = stbi__get8();
							_out_[z + 1] = stbi__get8();
							_out_[z + 0] = stbi__get8();
							z += 3;
							a = (byte)(easy == 2 ? stbi__get8() : 255);
							all_a |= a;
							if (target == 4)
								_out_[z++] = a;
						}
					}
					else
					{
						var bpp = info.bpp;
						for (i = 0; i < img_x; ++i)
						{
							var v = bpp == 16 ? (uint)stbi__get16le() : stbi__get32le();
							uint a = 0;
							_out_[z++] = (byte)(stbi__shiftsigned(v & mr, rshift, rcount) & 255);
							_out_[z++] = (byte)(stbi__shiftsigned(v & mg, gshift, gcount) & 255);
							_out_[z++] = (byte)(stbi__shiftsigned(v & mb, bshift, bcount) & 255);
							a = (uint)(ma != 0 ? stbi__shiftsigned(v & ma, ashift, acount) : 255);
							all_a |= a;
							if (target == 4)
								_out_[z++] = (byte)(a & 255);
						}
					}

					stbi__skip(pad);
				}
			}

			if (target == 4 && all_a == 0)
				for (i = 4 * img_x * img_y - 1; i >= 0; i -= 4)
					_out_[i] = 255;
			if (flip_vertically != 0)
			{
				byte t = 0;
				var ptr = new FakePtr<byte>(_out_);
				for (j = 0; j < img_y >> 1; ++j)
				{
					var p1 = ptr + j * img_x * target;
					var p2 = ptr + (img_y - 1 - j) * img_x * target;
					for (i = 0; i < img_x * target; ++i)
					{
						t = p1[i];
						p1[i] = p2[i];
						p2[i] = t;
					}
				}
			}

			if (requiredComponents != null && (int)requiredComponents.Value != target)
				_out_ = Conversion.stbi__convert_format(_out_, target, (int)requiredComponents.Value, (uint)img_x,
					(uint)img_y);

			return new ImageResult
			{
				Width = img_x,
				Height = img_y,
				SourceComponents = (ColorComponents)img_n,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)img_n,
				BitsPerChannel = 8,
				Data = _out_
			};
		}

		private static bool TestInternal(Stream stream)
		{
			var sz = 0;
			if (stream.ReadByte() != 'B')
				return false;
			if (stream.ReadByte() != 'M')
				return false;

			stream.stbi__get32le();
			stream.stbi__get16le();
			stream.stbi__get16le();
			stream.stbi__get32le();
			sz = (int)stream.stbi__get32le();
			var r = sz == 12 || sz == 40 || sz == 56 || sz == 108 || sz == 124;
			return r;
		}

		public static bool Test(Stream stream)
		{
			var r = TestInternal(stream);
			stream.Rewind();
			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var info = new stbi__bmp_data
			{
				all_a = 255
			};

			var decoder = new BmpDecoder(stream);
			try
			{
				decoder.stbi__bmp_parse_header(ref info);
			}
			catch (Exception)
			{
				return null;
			}
			finally
			{
				stream.Rewind();
			}

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = info.ma != 0 ? ColorComponents.RedGreenBlueAlpha : ColorComponents.RedGreenBlue,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new BmpDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	enum ColorComponents
	{
		Grey = 1,
		GreyAlpha = 2,
		RedGreenBlue = 3,
		RedGreenBlueAlpha = 4
	}
}

using StbImageSharp.Decoding;
using StbImageSharp.Utility;
using System;

namespace StbImageSharp
{
	internal static class Conversion
	{
		public static byte stbi__compute_y(int r, int g, int b)
		{
			return (byte)(((r * 77) + (g * 150) + (29 * b)) >> 8);
		}

		public static ushort stbi__compute_y_16(int r, int g, int b)
		{
			return (ushort)(((r * 77) + (g * 150) + (29 * b)) >> 8);
		}

		public static byte[] stbi__convert_format16(byte[] data, int img_n, int req_comp, uint x, uint y)
		{
			throw new NotImplementedException();
/*			int i = 0;
			int j = 0;
			if ((req_comp) == (img_n))
				return data;

			var good = new byte[req_comp * x * y * 2];
			FakePtr<byte> dataPtr = new FakePtr<byte>(data);
			FakePtr<byte> goodPtr = new FakePtr<byte>(good);
			for (j = (int)(0); (j) < ((int)(y)); ++j)
			{
				ushort* src = (ushort*)dataPtr + j * x * img_n;
				ushort* dest = (ushort*)goodPtr + j * x * req_comp;
				switch (((img_n) * 8 + (req_comp)))
				{
					case ((1) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 2)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(0xffff);
						}
						break;
					case ((1) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 3)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
						}
						break;
					case ((1) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 4)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
							dest[3] = (ushort)(0xffff);
						}
						break;
					case ((2) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 1)
						{
							dest[0] = (ushort)(src[0]);
						}
						break;
					case ((2) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 3)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
						}
						break;
					case ((2) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 4)
						{
							dest[0] = (ushort)(dest[1] = (ushort)(dest[2] = (ushort)(src[0])));
							dest[3] = (ushort)(src[1]);
						}
						break;
					case ((3) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 4)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(src[1]);
							dest[2] = (ushort)(src[2]);
							dest[3] = (ushort)(0xffff);
						}
						break;
					case ((3) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 1)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((3) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 2)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (ushort)(0xffff);
						}
						break;
					case ((4) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 1)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((4) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 2)
						{
							dest[0] = (ushort)(stbi__compute_y_16((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (ushort)(src[3]);
						}
						break;
					case ((4) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 3)
						{
							dest[0] = (ushort)(src[0]);
							dest[1] = (ushort)(src[1]);
							dest[2] = (ushort)(src[2]);
						}
						break;
					default:
						Decoder.stbi__err(""0"");
						break;
				}
			}

			return good;*/
		}

		public static byte[] stbi__convert_format(byte[] data, int img_n, int req_comp, uint x, uint y)
		{
			int i = 0;
			int j = 0;
			if ((req_comp) == (img_n))
				return data;

			var good = new byte[req_comp * x * y];
			for (j = (int)(0); (j) < ((int)(y)); ++j)
			{
				FakePtr<byte> src = new FakePtr<byte>(data, (int)(j * x * img_n));
				FakePtr<byte> dest = new FakePtr<byte>(good, (int)(j * x * req_comp));
				switch (((img_n) * 8 + (req_comp)))
				{
					case ((1) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 2)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(255);
						}
						break;
					case ((1) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 3)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
						}
						break;
					case ((1) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 1, dest += 4)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
							dest[3] = (byte)(255);
						}
						break;
					case ((2) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 1)
						{
							dest[0] = (byte)(src[0]);
						}
						break;
					case ((2) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 3)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
						}
						break;
					case ((2) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 2, dest += 4)
						{
							dest[0] = (byte)(dest[1] = (byte)(dest[2] = (byte)(src[0])));
							dest[3] = (byte)(src[1]);
						}
						break;
					case ((3) * 8 + (4)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 4)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(src[1]);
							dest[2] = (byte)(src[2]);
							dest[3] = (byte)(255);
						}
						break;
					case ((3) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 1)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((3) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 3, dest += 2)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (byte)(255);
						}
						break;
					case ((4) * 8 + (1)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 1)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
						}
						break;
					case ((4) * 8 + (2)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 2)
						{
							dest[0] = (byte)(stbi__compute_y((int)(src[0]), (int)(src[1]), (int)(src[2])));
							dest[1] = (byte)(src[3]);
						}
						break;
					case ((4) * 8 + (3)):
						for (i = (int)(x - 1); (i) >= (0); --i, src += 4, dest += 3)
						{
							dest[0] = (byte)(src[0]);
							dest[1] = (byte)(src[1]);
							dest[2] = (byte)(src[2]);
						}
						break;
					default:
						Decoder.stbi__err(""0"");
						break;
				}
			}

			return good;
		}

		public static byte[] stbi__convert_16_to_8(byte[] orig, int w, int h, int channels)
		{
			throw new NotImplementedException();

/*			int i = 0;
			int img_len = (int)(w * h * channels);
			var reduced = new byte[img_len];

			fixed (byte* ptr2 = &orig[0])
			{
				ushort* ptr = (ushort*)ptr2;
				for (i = (int)(0); (i) < (img_len); ++i)
				{
					reduced[i] = ((byte)((ptr[i] >> 8) & 0xFF));
				}
			}
			return reduced;*/
		}

		public static ushort[] stbi__convert_8_to_16(byte[] orig, int w, int h, int channels)
		{
			int i = 0;
			int img_len = (int)(w * h * channels);
			var enlarged = new ushort[img_len];
			for (i = (int)(0); (i) < (img_len); ++i)
			{
				enlarged[i] = ((ushort)((orig[i] << 8) + orig[i]));
			}

			return enlarged;
		}

		public static void stbi__vertical_flip(byte[] image, int w, int h, int bytes_per_pixel)
		{
			int row = 0;
			int bytes_per_row = w * bytes_per_pixel;
			byte[] temp = new byte[2048];
			for (row = (int)(0); (row) < (h >> 1); row++)
			{
				FakePtr<byte> row0 = new FakePtr<byte>(image, (int)(row * bytes_per_row));
				FakePtr<byte> row1 = new FakePtr<byte>(image, (int)((h - row - 1) * bytes_per_row));
				int bytes_left = bytes_per_row;
				while ((bytes_left) != 0)
				{
					int bytes_copy = (((bytes_left) < (2048)) ? bytes_left : 2048);
					temp.memcpy(row0, bytes_copy);
					row0.memcpy(row1, bytes_copy);
					row1.memcpy(temp, bytes_copy);
					row0 += bytes_copy;
					row1 += bytes_copy;
					bytes_left -= bytes_copy;
				}
			}
		}
	}
}

using StbImageSharp.Utility;
using System;
using System.IO;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class Decoder
	{
		public const int STBI__SCAN_load = 0;
		public const int STBI__SCAN_type = 1;
		public const int STBI__SCAN_header = 2;
		protected int img_x = 0;
		protected int img_y = 0;
		protected int img_n = 0;

		public Stream Stream { get; private set; }

		protected Decoder(Stream stream)
		{
			Stream = stream ?? throw new ArgumentNullException(nameof(stream));
		}

		protected uint stbi__get32be()
		{
			return Stream.stbi__get32be();
		}

		protected int stbi__get16be()
		{
			return Stream.stbi__get16be();
		}

		protected uint stbi__get32le()
		{
			return Stream.stbi__get32le();
		}

		protected int stbi__get16le()
		{
			return Stream.stbi__get16le();
		}

		protected byte stbi__get8()
		{
			return Stream.stbi__get8();
		}

		protected bool stbi__getn(byte[] buffer, int offset, int count)
		{
			var read = Stream.Read(buffer, offset, count);

			return read == count;
		}

		protected void stbi__skip(int count)
		{
			Stream.stbi__skip(count);
		}

		protected bool stbi__at_eof()
		{
			return Stream.Position == Stream.Length;
		}

		internal static void stbi__err(string message)
		{
			throw new Exception(message);
		}
	}
}

using System;

namespace StbImageSharp.Utility
{
	internal struct FakePtr<T> where T: new()
	{
		public static FakePtr<T> Null = new FakePtr<T>(null);

		public readonly T[] _array;

		public int Offset;

		public bool IsNull
		{
			get
			{
				return _array == null;
			}
		}

		public T this[int index]
		{
			get
			{
				return _array[Offset + index];
			}

			set
			{
				_array[Offset + index] = value;
			}
		}

		public T this[long index]
		{
			get
			{
				return _array[Offset + index];
			}

			set
			{
				_array[Offset + index] = value;
			}
		}

		public T Value
		{
			get
			{
				return this[0];
			}

			set
			{
				this[0] = value;
			}
		}

		public FakePtr(FakePtr<T> ptr, int offset)
		{
			Offset = ptr.Offset + offset;
			_array = ptr._array;
		}

		public FakePtr(T[] data, int offset)
		{
			Offset = offset;
			_array = data;
		}

		public FakePtr(T[] data): this(data, 0)
		{
		}

		public FakePtr(T value)
		{
			Offset = 0;
			_array = new T[1];
			_array[0] = value;
		}

		public void Clear(int count)
		{
			Array.Clear(_array, Offset, count);
		}

		public T GetAndIncrease()
		{
			var result = _array[Offset];
			++Offset;

			return result;
		}

		public void SetAndIncrease(T value)
		{
			_array[Offset] = value;
			++Offset;
		}

		public void Set(T value)
		{
			_array[Offset] = value;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, int offset)
		{
			return new FakePtr<T>(p._array) { Offset = p.Offset + offset };
		}

		public static FakePtr<T> operator -(FakePtr<T> p, int offset)
		{
			return p + -offset;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, uint offset)
		{
			return p + (int)offset;
		}

		public static FakePtr<T> operator -(FakePtr<T> p, uint offset)
		{
			return p - (int)offset;
		}

		public static FakePtr<T> operator +(FakePtr<T> p, long offset)
		{
			return p + (int)offset;
		}

		public static FakePtr<T> operator -(FakePtr<T> p, long offset)
		{
			return p - (int)offset;
		}

		public static FakePtr<T> operator ++(FakePtr<T> p)
		{
			return p + 1;
		}

		public static FakePtr<T> CreateWithSize(int size)
		{
			var result = new FakePtr<T>(new T[size]);

			for (int i = 0; i < size; ++i)
			{
				result[i] = new T();
			}

			return result;
		}

		public static FakePtr<T> CreateWithSize(long size)
		{
			return CreateWithSize((int)size);
		}

		public static FakePtr<T> Create()
		{
			return CreateWithSize(1);
		}

		public void memset(T value, int count)
		{
			_array.Set(Offset, count, value);
		}

		public void memcpy(FakePtr<T> b, int count)
		{
			Array.Copy(b._array, b.Offset, _array, Offset, count);
		}

		public void memcpy(T[] b, int count)
		{
			Array.Copy(b, 0, _array, Offset, count);
		}
	}
}
using System;
using System.IO;
using System.Runtime.InteropServices;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class GifDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		private struct stbi__gif_lzw
		{
			public short prefix;
			public byte first;
			public byte suffix;
		}

		private int w;
		private int h;
		private byte[] _out_;
		private byte[] background;
		private byte[] history;
		private int flags;
		private int bgindex;
		private int ratio;
		private int transparent;
		private int eflags;
		private int delay;
		private readonly byte[] pal;
		private readonly byte[] lpal;
		private readonly stbi__gif_lzw[] codes = new stbi__gif_lzw[8192];
		private byte[] color_table;
		private int parse;
		private int step;
		private int lflags;
		private int start_x;
		private int start_y;
		private int max_x;
		private int max_y;
		private int cur_x;
		private int cur_y;
		private int line_size;

		private GifDecoder(Stream stream) : base(stream)
		{
			pal = new byte[256 * 4];
			lpal = new byte[256 * 4];
		}

		private void stbi__gif_parse_colortable(byte[] pal, int num_entries, int transp)
		{
			int i;
			for (i = 0; i < num_entries; ++i)
			{
				pal[i * 4 + 2] = stbi__get8();
				pal[i * 4 + 1] = stbi__get8();
				pal[i * 4] = stbi__get8();
				pal[i * 4 + 3] = (byte)(transp == i ? 0 : 255);
			}
		}

		private int stbi__gif_header(out int comp, int is_info)
		{
			byte version = 0;
			if (stbi__get8() != 'G' || stbi__get8() != 'I' || stbi__get8() != 'F' || stbi__get8() != '8')
				stbi__err(""not GIF"");
			version = stbi__get8();
			if (version != '7' && version != '9')
				stbi__err(""not GIF"");
			if (stbi__get8() != 'a')
				stbi__err(""not GIF"");
			w = stbi__get16le();
			h = stbi__get16le();
			flags = stbi__get8();
			bgindex = stbi__get8();
			ratio = stbi__get8();
			transparent = -1;

			comp = 4;
			if (is_info != 0)
				return 1;
			if ((flags & 0x80) != 0)
				stbi__gif_parse_colortable(pal, 2 << (flags & 7), -1);
			return 1;
		}

		private void stbi__out_gif_code(ushort code)
		{
			var idx = 0;
			if (codes[code].prefix >= 0)
				stbi__out_gif_code((ushort)codes[code].prefix);
			if (cur_y >= max_y)
				return;
			idx = cur_x + cur_y;
			history[idx / 4] = 1;
			var c = new FakePtr<byte>(color_table, codes[code].suffix * 4);
			if (c[3] > 128)
			{
				var p = new FakePtr<byte>(_out_, idx);
				p[0] = c[2];
				p[1] = c[1];
				p[2] = c[0];
				p[3] = c[3];
			}

			cur_x += 4;
			if (cur_x >= max_x)
			{
				cur_x = start_x;
				cur_y += step;
				while (cur_y >= max_y && parse > 0)
				{
					step = (1 << parse) * line_size;
					cur_y = start_y + (step >> 1);
					--parse;
				}
			}
		}

		private byte[] stbi__process_gif_raster()
		{
			byte lzw_cs = 0;
			var len = 0;
			var init_code = 0;
			uint first = 0;
			var codesize = 0;
			var codemask = 0;
			var avail = 0;
			var oldcode = 0;
			var bits = 0;
			var valid_bits = 0;
			var clear = 0;
			lzw_cs = stbi__get8();
			if (lzw_cs > 12)
				return null;
			clear = 1 << lzw_cs;
			first = 1;
			codesize = lzw_cs + 1;
			codemask = (1 << codesize) - 1;
			bits = 0;
			valid_bits = 0;
			for (init_code = 0; init_code < clear; init_code++)
			{
				codes[init_code].prefix = -1;
				codes[init_code].first = (byte)init_code;
				codes[init_code].suffix = (byte)init_code;
			}

			avail = clear + 2;
			oldcode = -1;
			len = 0;
			for (; ; )
				if (valid_bits < codesize)
				{
					if (len == 0)
					{
						len = stbi__get8();
						if (len == 0)
							return _out_;
					}

					--len;
					bits |= stbi__get8() << valid_bits;
					valid_bits += 8;
				}
				else
				{
					var code = bits & codemask;
					bits >>= codesize;
					valid_bits -= codesize;
					if (code == clear)
					{
						codesize = lzw_cs + 1;
						codemask = (1 << codesize) - 1;
						avail = clear + 2;
						oldcode = -1;
						first = 0;
					}
					else if (code == clear + 1)
					{
						stbi__skip(len);
						while ((len = stbi__get8()) > 0) stbi__skip(len);
						return _out_;
					}
					else if (code <= avail)
					{
						if (first != 0) stbi__err(""no clear code"");
						if (oldcode >= 0)
						{
							var idx = avail++;
							if (avail > 8192) stbi__err(""too many codes"");
							codes[idx].prefix = (short)oldcode;
							codes[idx].first = codes[oldcode].first;
							codes[idx].suffix = code == avail ? codes[idx].first : codes[code].first;
						}
						else if (code == avail)
						{
							stbi__err(""illegal code in raster"");
						}

						stbi__out_gif_code((ushort)code);
						if ((avail & codemask) == 0 && avail <= 0x0FFF)
						{
							codesize++;
							codemask = (1 << codesize) - 1;
						}

						oldcode = code;
					}
					else
					{
						stbi__err(""illegal code in raster"");
					}
				}
		}

		private byte[] stbi__gif_load_next(out int comp, FakePtr<byte>? two_back)
		{
			comp = 0;

			var dispose = 0;
			var first_frame = 0;
			var pi = 0;
			var pcount = 0;
			first_frame = 0;
			if (_out_ == null)
			{
				if (stbi__gif_header(out comp, 0) == 0)
					return null;
				pcount = w * h;
				_out_ = new byte[4 * pcount];
				Array.Clear(_out_, 0, _out_.Length);
				background = new byte[4 * pcount];
				Array.Clear(background, 0, background.Length);
				history = new byte[pcount];
				Array.Clear(history, 0, history.Length);
				first_frame = 1;
			}
			else
			{
				var ptr = new FakePtr<byte>(_out_);
				dispose = (eflags & 0x1C) >> 2;
				pcount = w * h;
				if (dispose == 3 && two_back == null) dispose = 2;
				if (dispose == 3)
				{
					for (pi = 0; pi < pcount; ++pi)
						if (history[pi] != 0)
							new FakePtr<byte>(ptr, pi * 4).memcpy(new FakePtr<byte>(two_back.Value, pi * 4), 4);
				}
				else if (dispose == 2)
				{
					for (pi = 0; pi < pcount; ++pi)
						if (history[pi] != 0)
							new FakePtr<byte>(ptr, pi * 4).memcpy(new FakePtr<byte>(background, pi * 4), 4);
				}

				new FakePtr<byte>(background).memcpy(ptr, 4 * w * h);
			}

			Array.Clear(history, 0, w * h);
			for (; ; )
			{
				var tag = (int)stbi__get8();
				switch (tag)
				{
					case 0x2C:
					{
						var x = 0;
						var y = 0;
						var w = 0;
						var h = 0;
						byte[] o;
						x = stbi__get16le();
						y = stbi__get16le();
						w = stbi__get16le();
						h = stbi__get16le();
						if (x + w > w || y + h > h)
							stbi__err(""bad Image Descriptor"");
						line_size = w * 4;
						start_x = x * 4;
						start_y = y * line_size;
						max_x = start_x + w * 4;
						max_y = start_y + h * line_size;
						cur_x = start_x;
						cur_y = start_y;
						if (w == 0)
							cur_y = max_y;
						lflags = stbi__get8();
						if ((lflags & 0x40) != 0)
						{
							step = 8 * line_size;
							parse = 3;
						}
						else
						{
							step = line_size;
							parse = 0;
						}

						if ((lflags & 0x80) != 0)
						{
							stbi__gif_parse_colortable(lpal, 2 << (lflags & 7),
								(eflags & 0x01) != 0 ? transparent : -1);
							color_table = lpal;
						}
						else if ((flags & 0x80) != 0)
						{
							color_table = pal;
						}
						else
						{
							stbi__err(""missing color table"");
						}

						o = stbi__process_gif_raster();
						if (o == null)
							return null;
						pcount = w * h;
						if (first_frame != 0 && bgindex > 0)
							for (pi = 0; pi < pcount; ++pi)
								if (history[pi] == 0)
								{
									pal[bgindex * 4 + 3] = 255;
									new FakePtr<byte>(_out_, pi * 4).memcpy(new FakePtr<byte>(pal, bgindex), 4);
								}

						return o;
					}
					case 0x21:
					{
						var len = 0;
						var ext = (int)stbi__get8();
						if (ext == 0xF9)
						{
							len = stbi__get8();
							if (len == 4)
							{
								eflags = stbi__get8();
								delay = 10 * stbi__get16le();
								if (transparent >= 0) pal[transparent * 4 + 3] = 255;
								if ((eflags & 0x01) != 0)
								{
									transparent = stbi__get8();
									if (transparent >= 0) pal[transparent * 4 + 3] = 0;
								}
								else
								{
									stbi__skip(1);
									transparent = -1;
								}
							}
							else
							{
								stbi__skip(len);
								break;
							}
						}

						while ((len = stbi__get8()) != 0) stbi__skip(len);
						break;
					}
					case 0x3B:
						return null;
					default:
						stbi__err(""unknown code"");
						break;
				}
			}
		}

	/*		private void* stbi__load_gif_main(int** delays, int* x, int* y, int* z, int* comp, int req_comp)
			{
				if ((IsGif(Stream)))
				{
					int layers = (int)(0);
					byte* u = null;
					byte* _out_ = null;
					byte* two_back = null;
					int stride = 0;
					if ((delays) != null)
					{
						*delays = null;
					}
					do
					{
						u = stbi__gif_load_next(comp, (int)(req_comp), two_back);
						if ((u) != null)
						{
							*x = (int)(w);
							*y = (int)(h);
							++layers;
							stride = (int)(w * h * 4);
							if ((_out_) != null)
							{
								_out_ = (byte*)(CRuntime.realloc(_out_, (ulong)(layers * stride)));
								if ((delays) != null)
								{
									*delays = (int*)(CRuntime.realloc(*delays, (ulong)(sizeof(int) * layers)));
								}
							}
							else
							{
								_out_ = (byte*)(Utility.stbi__malloc((ulong)(layers * stride)));
								if ((delays) != null)
								{
									*delays = (int*)(Utility.stbi__malloc((ulong)(layers * sizeof(int))));
								}
							}
							CRuntime.memcpy(_out_ + ((layers - 1) * stride), u, (ulong)(stride));
							if ((layers) >= (2))
							{
								two_back = _out_ - 2 * stride;
							}
							if ((delays) != null)
							{
								(*delays)[layers - 1U] = (int)(delay);
							}
						}
					}
					while (u != null);
					CRuntime.free(_out_);
					CRuntime.free(history);
					CRuntime.free(background);
					if (((req_comp) != 0) && (req_comp != 4))
						_out_ = stbi__convert_format(_out_, (int)(4), (int)(req_comp), (uint)(layers * w), (uint)(h));
					*z = (int)(layers);
					return _out_;
				}
				else
				{
					stbi__err(""not GIF"");
				}

			}*/

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			int comp;
			var u = stbi__gif_load_next(out comp, null);
			if (u == null) throw new Exception(""could not decode gif"");

			if (requiredComponents != null && requiredComponents.Value != ColorComponents.RedGreenBlueAlpha)
				u = Conversion.stbi__convert_format(u, 4, (int)requiredComponents.Value, (uint)w, (uint)h);

			return new ImageResult
			{
				Width = w,
				Height = h,
				SourceComponents = (ColorComponents)comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)comp,
				BitsPerChannel = 8,
				Data = u
			};
		}

		private static bool InternalTest(Stream stream)
		{
			var sz = 0;
			if (stream.stbi__get8() != 'G' || stream.stbi__get8() != 'I' || stream.stbi__get8() != 'F' ||
				stream.stbi__get8() != '8')
				return false;
			sz = stream.stbi__get8();
			if (sz != '9' && sz != '7')
				return false;
			if (stream.stbi__get8() != 'a')
				return false;
			return true;
		}

		public static bool Test(Stream stream)
		{
			var result = InternalTest(stream);
			stream.Rewind();
			return result;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new GifDecoder(stream);

			int comp;
			var r = decoder.stbi__gif_header(out comp, 1);
			stream.Rewind();
			if (r == 0) return null;

			return new ImageInfo
			{
				Width = decoder.w,
				Height = decoder.h,
				ColorComponents = (ColorComponents)comp,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new GifDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
using System;
using System.IO;

namespace StbImageSharp.Utility
{
	internal static class IOUtils
	{
		public static void Rewind(this Stream stream)
		{
			stream.Seek(0, SeekOrigin.Begin);
		}

		public static byte stbi__get8(this Stream s)
		{
			int b = s.ReadByte();
			if (b == -1)
			{
				throw new Exception(""EOF"");
			}

			return (byte)b;
		}

		public static int stbi__get16be(this Stream s)
		{
			int z = s.stbi__get8();
			return (z << 8) + s.stbi__get8();
		}

		public static uint stbi__get32be(this Stream s)
		{
			uint z = (uint)stbi__get16be(s);
			return (uint)((z << 16) + stbi__get16be(s));
		}

		public static int stbi__get16le(this Stream s)
		{
			int z = s.stbi__get8();
			return z + (s.stbi__get8() << 8);
		}

		public static uint stbi__get32le(this Stream s)
		{
			uint z = (uint)(stbi__get16le(s));
			return (uint)(z + (stbi__get16le(s) << 16));
		}

		public static void stbi__skip(this Stream s, int skip)
		{
			s.Seek(skip, SeekOrigin.Current);
		}
	}
}

using StbImageSharp.Decoding;
using System.IO;

namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	struct ImageInfo
	{
		public int Width;
		public int Height;
		public ColorComponents ColorComponents;
		public int BitsPerChannel;

		public static ImageInfo? FromStream(Stream stream)
		{
			ImageInfo? info = null;

			if (JpgDecoder.Test(stream))
			{
				info = JpgDecoder.Info(stream);
			}
			else if (PngDecoder.Test(stream))
			{
				info = PngDecoder.Info(stream);
			}
			else if (BmpDecoder.Test(stream))
			{
				info = BmpDecoder.Info(stream);
			}
			else if (GifDecoder.Test(stream))
			{
				info = GifDecoder.Info(stream);
			}
			else if (PsdDecoder.Test(stream))
			{
				info = PsdDecoder.Info(stream);
			}
			else if (TgaDecoder.Test(stream))
			{
				info = TgaDecoder.Info(stream);
			}

			return info;
		}
	}
}

using StbImageSharp.Decoding;
using System.IO;

namespace StbImageSharp
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class ImageResult
	{
		public int Width { get; set; }
		public int Height { get; set; }
		public ColorComponents ColorComponents { get; set; }
		public ColorComponents SourceComponents { get; set; }

		/// <summary>
		/// Either 8 or 16
		/// </summary>
		public int BitsPerChannel { get; set; }
		public byte[] Data { get; set; }

		public static ImageResult FromMemory(byte[] data, ColorComponents? requiredComponents = null, bool use8BitsPerChannel = true)
		{
			using (var stream = new MemoryStream(data))
			{
				return FromStream(stream, requiredComponents, use8BitsPerChannel);
			}
		}

		public static ImageResult FromStream(Stream stream, ColorComponents? requiredComponents = null, bool use8BitsPerChannel = true)
		{
			ImageResult result = null;
			if (JpgDecoder.Test(stream))
			{
				result = JpgDecoder.Decode(stream, requiredComponents);
			}
			else if (PngDecoder.Test(stream))
			{
				result = PngDecoder.Decode(stream, requiredComponents);
			}
			else if (BmpDecoder.Test(stream))
			{
				result = BmpDecoder.Decode(stream, requiredComponents);
			}
			else if (GifDecoder.Test(stream))
			{
				result = GifDecoder.Decode(stream, requiredComponents);
			}
			else if (PsdDecoder.Test(stream))
			{
				result = PsdDecoder.Decode(stream, requiredComponents);
			}
			else if (TgaDecoder.Test(stream))
			{
				result = TgaDecoder.Decode(stream, requiredComponents);
			}

			if (result == null)
			{
				Decoder.stbi__err(""unknown image type"");
			}

			if (use8BitsPerChannel && result.BitsPerChannel != 8)
			{
				result.Data = Conversion.stbi__convert_16_to_8(result.Data, result.Width, result.Height, (int)result.ColorComponents);
			}

			return result;
		}
	}
}
using System;
using System.IO;
using System.Runtime.InteropServices;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
	[StructLayout(LayoutKind.Sequential)]
	internal struct img_comp
	{
		public int id;
		public int h, v;
		public int tq;
		public int hd, ha;
		public int dc_pred;

		public int x, y, w2, h2;
		public byte[] raw_data;
		public FakePtr<byte> data;
		public short[] raw_coeff;
		public FakePtr<short> coeff; // progressive only
		public byte[] linebuf;
		public int coeff_w, coeff_h; // number of 8x8 coefficient blocks
	}

	internal delegate void idct_block_kernel(FakePtr<byte> output, int out_stride, FakePtr<short> data);

	internal delegate void YCbCr_to_RGB_kernel(FakePtr<byte> output, FakePtr<byte> y, FakePtr<byte> pcb,
		FakePtr<byte> pcr, int count, int step);

	internal delegate FakePtr<byte> Resampler(FakePtr<byte> a, FakePtr<byte> b, FakePtr<byte> c, int d, int e);

	internal class stbi__resample
	{
		public int hs;
		public FakePtr<byte> line0;
		public FakePtr<byte> line1;
		public Resampler resample;
		public int vs;
		public int w_lores;
		public int ypos;
		public int ystep;
	}

#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class JpgDecoder : Decoder
	{
		private class stbi__huffman
		{
			public readonly ushort[] code = new ushort[256];
			public readonly int[] delta = new int[17];
			public readonly byte[] fast = new byte[1 << 9];
			public readonly uint[] maxcode = new uint[18];
			public readonly byte[] size = new byte[257];
			public readonly byte[] values = new byte[256];
		}

		private const int STBI__ZFAST_BITS = 9;

		private static readonly uint[] stbi__bmask =
			{0, 1, 3, 7, 15, 31, 63, 127, 255, 511, 1023, 2047, 4095, 8191, 16383, 32767, 65535};

		private static readonly int[] stbi__jbias =
			{0, -1, -3, -7, -15, -31, -63, -127, -255, -511, -1023, -2047, -4095, -8191, -16383, -32767};

		private static readonly byte[] stbi__jpeg_dezigzag =
		{
			0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7,
			14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46,
			53, 60, 61, 54, 47, 55, 62, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63
		};

		private readonly stbi__huffman[] huff_dc = new stbi__huffman[4];
		private readonly stbi__huffman[] huff_ac = new stbi__huffman[4];
		private readonly ushort[][] dequant;

		private readonly short[][] fast_ac;

		// sizes for components, interleaved MCUs
		private int img_h_max, img_v_max;
		private int img_mcu_x, img_mcu_y;
		private int img_mcu_w, img_mcu_h;

		// definition of jpeg image component
		private readonly img_comp[] img_comp = new img_comp[4];

		private uint code_buffer; // jpeg entropy-coded buffer
		private int code_bits; // number of valid bits
		private byte marker; // marker seen while filling entropy buffer
		private int nomore; // flag if we saw a marker so must stop

		private int progressive;
		private int spec_start;
		private int spec_end;
		private int succ_high;
		private int succ_low;
		private int eob_run;
		private int jfif;
		private int app14_color_transform; // Adobe APP14 tag
		private int rgb;

		private int scan_n;
		private readonly int[] order = new int[4];
		private int restart_interval, todo;

		// kernels
		private idct_block_kernel idct_block_kernel;
		private YCbCr_to_RGB_kernel YCbCr_to_RGB_kernel;
		private Resampler resample_row_hv_2_kernel;

		private JpgDecoder(Stream stream) : base(stream)
		{
			for (var i = 0; i < 4; ++i)
			{
				huff_ac[i] = new stbi__huffman();
				huff_dc[i] = new stbi__huffman();
			}

			for (var i = 0; i < img_comp.Length; ++i) img_comp[i] = new img_comp();

			fast_ac = new short[4][];
			for (var i = 0; i < fast_ac.Length; ++i) fast_ac[i] = new short[1 << STBI__ZFAST_BITS];

			dequant = new ushort[4][];
			for (var i = 0; i < dequant.Length; ++i) dequant[i] = new ushort[64];
		}

		private static int stbi__build_huffman(stbi__huffman h, int[] count)
		{
			var i = 0;
			var j = 0;
			var k = 0;
			uint code = 0;
			for (i = 0; i < 16; ++i)
				for (j = 0; j < count[i]; ++j)
					h.size[k++] = (byte)(i + 1);
			h.size[k] = 0;
			code = 0;
			k = 0;
			for (j = 1; j <= 16; ++j)
			{
				h.delta[j] = (int)(k - code);
				if (h.size[k] == j)
				{
					while (h.size[k] == j) h.code[k++] = (ushort)code++;
					if (code - 1 >= 1u << j)
						stbi__err(""bad code lengths"");
				}

				h.maxcode[j] = code << (16 - j);
				code <<= 1;
			}

			h.maxcode[j] = 0xffffffff;
			h.fast.Set((byte)255);
			for (i = 0; i < k; ++i)
			{
				var s = (int)h.size[i];
				if (s <= 9)
				{
					var c = h.code[i] << (9 - s);
					var m = 1 << (9 - s);
					for (j = 0; j < m; ++j) h.fast[c + j] = (byte)i;
				}
			}

			return 1;
		}

		private static void stbi__build_fast_ac(short[] fast_ac, stbi__huffman h)
		{
			var i = 0;
			for (i = 0; i < 1 << 9; ++i)
			{
				var fast = h.fast[i];
				fast_ac[i] = 0;
				if (fast < 255)
				{
					var rs = (int)h.values[fast];
					var run = (rs >> 4) & 15;
					var magbits = rs & 15;
					var len = (int)h.size[fast];
					if (magbits != 0 && len + magbits <= 9)
					{
						var k = ((i << len) & ((1 << 9) - 1)) >> (9 - magbits);
						var m = 1 << (magbits - 1);
						if (k < m)
							k += (int)((~0U << magbits) + 1);
						if (k >= -128 && k <= 127)
							fast_ac[i] = (short)(k * 256 + run * 16 + len + magbits);
					}
				}
			}
		}

		private void stbi__grow_buffer_unsafe()
		{
			do
			{
				var b = (uint)(nomore != 0 ? 0 : stbi__get8());
				if (b == 0xff)
				{
					var c = (int)stbi__get8();
					while (c == 0xff) c = stbi__get8();
					if (c != 0)
					{
						marker = (byte)c;
						nomore = 1;
						return;
					}
				}

				code_buffer |= b << (24 - code_bits);
				code_bits += 8;
			} while (code_bits <= 24);
		}

		private int stbi__jpeg_huff_decode(stbi__huffman h)
		{
			uint temp = 0;
			var c = 0;
			var k = 0;
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
			k = h.fast[c];
			if (k < 255)
			{
				var s = (int)h.size[k];
				if (s > code_bits)
					return -1;
				code_buffer <<= s;
				code_bits -= s;
				return h.values[k];
			}

			temp = code_buffer >> 16;
			for (k = 9 + 1; ; ++k)
				if (temp < h.maxcode[k])
					break;
			if (k == 17)
			{
				code_bits -= 16;
				return -1;
			}

			if (k > code_bits)
				return -1;
			c = (int)(((code_buffer >> (32 - k)) & stbi__bmask[k]) + h.delta[k]);
			code_bits -= k;
			code_buffer <<= k;
			return h.values[c];
		}

		private int stbi__extend_receive(int n)
		{
			uint k = 0;
			var sgn = 0;
			if (code_bits < n)
				stbi__grow_buffer_unsafe();
			sgn = (int)code_buffer >> 31;
			k = MathExtensions._lrotl(code_buffer, n);
			code_buffer = k & ~stbi__bmask[n];
			k &= stbi__bmask[n];
			code_bits -= n;
			return (int)(k + (stbi__jbias[n] & ~sgn));
		}

		private int stbi__jpeg_get_bits(int n)
		{
			uint k = 0;
			if (code_bits < n)
				stbi__grow_buffer_unsafe();
			k = MathExtensions._lrotl(code_buffer, n);
			code_buffer = k & ~stbi__bmask[n];
			k &= stbi__bmask[n];
			code_bits -= n;
			return (int)k;
		}

		private int stbi__jpeg_get_bit()
		{
			uint k = 0;
			if (code_bits < 1)
				stbi__grow_buffer_unsafe();
			k = code_buffer;
			code_buffer <<= 1;
			--code_bits;
			return (int)(k & 0x80000000);
		}

		private int stbi__jpeg_decode_block(short[] data, stbi__huffman hdc, stbi__huffman hac, short[] fac, int b,
			ushort[] dequant)
		{
			var diff = 0;
			var dc = 0;
			var k = 0;
			var t = 0;
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			t = stbi__jpeg_huff_decode(hdc);
			if (t < 0)
				stbi__err(""bad huffman code"");

			Array.Clear(data, 0, data.Length);
			diff = t != 0 ? stbi__extend_receive(t) : 0;
			dc = img_comp[b].dc_pred + diff;
			img_comp[b].dc_pred = dc;
			data[0] = (short)(dc * dequant[0]);
			k = 1;
			do
			{
				uint zig = 0;
				var c = 0;
				var r = 0;
				var s = 0;
				if (code_bits < 16)
					stbi__grow_buffer_unsafe();
				c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
				r = fac[c];
				if (r != 0)
				{
					k += (r >> 4) & 15;
					s = r & 15;
					code_buffer <<= s;
					code_bits -= s;
					zig = stbi__jpeg_dezigzag[k++];
					data[zig] = (short)((r >> 8) * dequant[zig]);
				}
				else
				{
					var rs = stbi__jpeg_huff_decode(hac);
					if (rs < 0)
						stbi__err(""bad huffman code"");
					s = rs & 15;
					r = rs >> 4;
					if (s == 0)
					{
						if (rs != 0xf0)
							break;
						k += 16;
					}
					else
					{
						k += r;
						zig = stbi__jpeg_dezigzag[k++];
						data[zig] = (short)(stbi__extend_receive(s) * dequant[zig]);
					}
				}
			} while (k < 64);

			return 1;
		}

		private int stbi__jpeg_decode_block_prog_dc(FakePtr<short> data, stbi__huffman hdc, int b)
		{
			var diff = 0;
			var dc = 0;
			var t = 0;
			if (spec_end != 0)
				stbi__err(""can't merge dc and ac"");
			if (code_bits < 16)
				stbi__grow_buffer_unsafe();
			if (succ_high == 0)
			{
				data.Clear(64);
				t = stbi__jpeg_huff_decode(hdc);
				diff = t != 0 ? stbi__extend_receive(t) : 0;
				dc = img_comp[b].dc_pred + diff;
				img_comp[b].dc_pred = dc;
				data[0] = (short)(dc << succ_low);
			}
			else
			{
				if (stbi__jpeg_get_bit() != 0)
					data[0] += (short)(1 << succ_low);
			}

			return 1;
		}

		private int stbi__jpeg_decode_block_prog_ac(FakePtr<short> data, stbi__huffman hac, short[] fac)
		{
			var k = 0;
			if (spec_start == 0)
				stbi__err(""can't merge dc and ac"");
			if (succ_high == 0)
			{
				var shift = succ_low;
				if (eob_run != 0)
				{
					--eob_run;
					return 1;
				}

				k = spec_start;
				do
				{
					uint zig = 0;
					var c = 0;
					var r = 0;
					var s = 0;
					if (code_bits < 16)
						stbi__grow_buffer_unsafe();
					c = (int)((code_buffer >> (32 - 9)) & ((1 << 9) - 1));
					r = fac[c];
					if (r != 0)
					{
						k += (r >> 4) & 15;
						s = r & 15;
						code_buffer <<= s;
						code_bits -= s;
						zig = stbi__jpeg_dezigzag[k++];
						data[zig] = (short)((r >> 8) << shift);
					}
					else
					{
						var rs = stbi__jpeg_huff_decode(hac);
						if (rs < 0)
							stbi__err(""bad huffman code"");
						s = rs & 15;
						r = rs >> 4;
						if (s == 0)
						{
							if (r < 15)
							{
								eob_run = 1 << r;
								if (r != 0)
									eob_run += stbi__jpeg_get_bits(r);
								--eob_run;
								break;
							}

							k += 16;
						}
						else
						{
							k += r;
							zig = stbi__jpeg_dezigzag[k++];
							data[zig] = (short)(stbi__extend_receive(s) << shift);
						}
					}
				} while (k <= spec_end);
			}
			else
			{
				var bit = (short)(1 << succ_low);
				if (eob_run != 0)
				{
					--eob_run;
					for (k = spec_start; k <= spec_end; ++k)
					{
						var idx = stbi__jpeg_dezigzag[k];
						var value = data[idx];
						if (value != 0)
							if (stbi__jpeg_get_bit() != 0)
								if ((value & bit) == 0)
								{
									if (value > 0)
										data[idx] += bit;
									else
										data[idx] -= bit;
								}
					}
				}
				else
				{
					k = spec_start;
					do
					{
						var r = 0;
						var s = 0;
						var rs = stbi__jpeg_huff_decode(hac);
						if (rs < 0)
							stbi__err(""bad huffman code"");
						s = rs & 15;
						r = rs >> 4;
						if (s == 0)
						{
							if (r < 15)
							{
								eob_run = (1 << r) - 1;
								if (r != 0)
									eob_run += stbi__jpeg_get_bits(r);
								r = 64;
							}
						}
						else
						{
							if (s != 1)
								stbi__err(""bad huffman code"");
							if (stbi__jpeg_get_bit() != 0)
								s = bit;
							else
								s = -bit;
						}

						while (k <= spec_end)
						{
							var idx = stbi__jpeg_dezigzag[k++];
							var value = data[idx];
							if (value != 0)
							{
								if (stbi__jpeg_get_bit() != 0)
									if ((value & bit) == 0)
									{
										if (value > 0)
											data[idx] += bit;
										else
											data[idx] -= bit;
									}
							}
							else
							{
								if (r == 0)
								{
									data[idx] = (short)s;
									break;
								}

								--r;
							}
						}
					} while (k <= spec_end);
				}
			}

			return 1;
		}

		private static byte stbi__clamp(int x)
		{
			if (x < 0)
				return 0;
			if (x > 255)
				return 255;

			return (byte)x;
		}

		private static void stbi__idct_block(FakePtr<byte> _out_, int out_stride, FakePtr<short> data)
		{
			var i = 0;
			var val = new int[64];
			var v = new FakePtr<int>(val);
			FakePtr<byte> o;
			var d = data;
			for (i = 0; i < 8; ++i, ++d, ++v)
				if (d[8] == 0 && d[16] == 0 && d[24] == 0 && d[32] == 0 && d[40] == 0 && d[48] == 0 && d[56] == 0)
				{
					var dcterm = d[0] * 4;
					v[0] = v[8] = v[16] = v[24] = v[32] = v[40] = v[48] = v[56] = dcterm;
				}
				else
				{
					var t0 = 0;
					var t1 = 0;
					var t2 = 0;
					var t3 = 0;
					var p1 = 0;
					var p2 = 0;
					var p3 = 0;
					var p4 = 0;
					var p5 = 0;
					var x0 = 0;
					var x1 = 0;
					var x2 = 0;
					var x3 = 0;
					p2 = d[16];
					p3 = d[48];
					p1 = (p2 + p3) * (int)(0.5411961f * 4096 + 0.5);
					t2 = p1 + p3 * (int)(-1.847759065f * 4096 + 0.5);
					t3 = p1 + p2 * (int)(0.765366865f * 4096 + 0.5);
					p2 = d[0];
					p3 = d[32];
					t0 = (p2 + p3) * 4096;
					t1 = (p2 - p3) * 4096;
					x0 = t0 + t3;
					x3 = t0 - t3;
					x1 = t1 + t2;
					x2 = t1 - t2;
					t0 = d[56];
					t1 = d[40];
					t2 = d[24];
					t3 = d[8];
					p3 = t0 + t2;
					p4 = t1 + t3;
					p1 = t0 + t3;
					p2 = t1 + t2;
					p5 = (p3 + p4) * (int)(1.175875602f * 4096 + 0.5);
					t0 = t0 * (int)(0.298631336f * 4096 + 0.5);
					t1 = t1 * (int)(2.053119869f * 4096 + 0.5);
					t2 = t2 * (int)(3.072711026f * 4096 + 0.5);
					t3 = t3 * (int)(1.501321110f * 4096 + 0.5);
					p1 = p5 + p1 * (int)(-0.899976223f * 4096 + 0.5);
					p2 = p5 + p2 * (int)(-2.562915447f * 4096 + 0.5);
					p3 = p3 * (int)(-1.961570560f * 4096 + 0.5);
					p4 = p4 * (int)(-0.390180644f * 4096 + 0.5);
					t3 += p1 + p4;
					t2 += p2 + p3;
					t1 += p2 + p4;
					t0 += p1 + p3;
					x0 += 512;
					x1 += 512;
					x2 += 512;
					x3 += 512;
					v[0] = (x0 + t3) >> 10;
					v[56] = (x0 - t3) >> 10;
					v[8] = (x1 + t2) >> 10;
					v[48] = (x1 - t2) >> 10;
					v[16] = (x2 + t1) >> 10;
					v[40] = (x2 - t1) >> 10;
					v[24] = (x3 + t0) >> 10;
					v[32] = (x3 - t0) >> 10;
				}

			for (i = 0, v = new FakePtr<int>(val), o = _out_; i < 8; ++i, v += 8, o += out_stride)
			{
				var t0 = 0;
				var t1 = 0;
				var t2 = 0;
				var t3 = 0;
				var p1 = 0;
				var p2 = 0;
				var p3 = 0;
				var p4 = 0;
				var p5 = 0;
				var x0 = 0;
				var x1 = 0;
				var x2 = 0;
				var x3 = 0;
				p2 = v[2];
				p3 = v[6];
				p1 = (p2 + p3) * (int)(0.5411961f * 4096 + 0.5);
				t2 = p1 + p3 * (int)(-1.847759065f * 4096 + 0.5);
				t3 = p1 + p2 * (int)(0.765366865f * 4096 + 0.5);
				p2 = v[0];
				p3 = v[4];
				t0 = (p2 + p3) * 4096;
				t1 = (p2 - p3) * 4096;
				x0 = t0 + t3;
				x3 = t0 - t3;
				x1 = t1 + t2;
				x2 = t1 - t2;
				t0 = v[7];
				t1 = v[5];
				t2 = v[3];
				t3 = v[1];
				p3 = t0 + t2;
				p4 = t1 + t3;
				p1 = t0 + t3;
				p2 = t1 + t2;
				p5 = (p3 + p4) * (int)(1.175875602f * 4096 + 0.5);
				t0 = t0 * (int)(0.298631336f * 4096 + 0.5);
				t1 = t1 * (int)(2.053119869f * 4096 + 0.5);
				t2 = t2 * (int)(3.072711026f * 4096 + 0.5);
				t3 = t3 * (int)(1.501321110f * 4096 + 0.5);
				p1 = p5 + p1 * (int)(-0.899976223f * 4096 + 0.5);
				p2 = p5 + p2 * (int)(-2.562915447f * 4096 + 0.5);
				p3 = p3 * (int)(-1.961570560f * 4096 + 0.5);
				p4 = p4 * (int)(-0.390180644f * 4096 + 0.5);
				t3 += p1 + p4;
				t2 += p2 + p3;
				t1 += p2 + p4;
				t0 += p1 + p3;
				x0 += 65536 + (128 << 17);
				x1 += 65536 + (128 << 17);
				x2 += 65536 + (128 << 17);
				x3 += 65536 + (128 << 17);
				o[0] = stbi__clamp((x0 + t3) >> 17);
				o[7] = stbi__clamp((x0 - t3) >> 17);
				o[1] = stbi__clamp((x1 + t2) >> 17);
				o[6] = stbi__clamp((x1 - t2) >> 17);
				o[2] = stbi__clamp((x2 + t1) >> 17);
				o[5] = stbi__clamp((x2 - t1) >> 17);
				o[3] = stbi__clamp((x3 + t0) >> 17);
				o[4] = stbi__clamp((x3 - t0) >> 17);
			}
		}

		private byte stbi__get_marker()
		{
			byte x = 0;
			if (marker != 0xff)
			{
				x = marker;
				marker = 0xff;
				return x;
			}

			x = stbi__get8();
			if (x != 0xff)
				return 0xff;
			while (x == 0xff) x = stbi__get8();
			return x;
		}

		private void stbi__jpeg_reset()
		{
			code_bits = 0;
			code_buffer = 0;
			nomore = 0;
			img_comp[0].dc_pred = img_comp[1].dc_pred = img_comp[2].dc_pred = img_comp[3].dc_pred = 0;
			marker = 0xff;
			todo = restart_interval != 0 ? restart_interval : 0x7fffffff;
			eob_run = 0;
		}

		private int stbi__parse_entropy_coded_data()
		{
			stbi__jpeg_reset();
			if (progressive == 0)
			{
				if (scan_n == 1)
				{
					var i = 0;
					var j = 0;
					var data = new short[64];
					var n = order[0];
					var w = (img_comp[n].x + 7) >> 3;
					var h = (img_comp[n].y + 7) >> 3;
					for (j = 0; j < h; ++j)
						for (i = 0; i < w; ++i)
						{
							var ha = img_comp[n].ha;
							if (stbi__jpeg_decode_block(data, huff_dc[img_comp[n].hd], huff_ac[ha], fast_ac[ha], n,
									dequant[img_comp[n].tq]) == 0)
								return 0;
							idct_block_kernel(new FakePtr<byte>(img_comp[n].data, img_comp[n].w2 * j * 8 + i * 8),
								img_comp[n].w2,
								new FakePtr<short>(data));
							if (--todo <= 0)
							{
								if (code_bits < 24)
									stbi__grow_buffer_unsafe();
								if (!(marker >= 0xd0 && marker <= 0xd7))
									return 1;
								stbi__jpeg_reset();
							}
						}

					return 1;
				}
				else
				{
					var i = 0;
					var j = 0;
					var k = 0;
					var x = 0;
					var y = 0;
					var data = new short[64];
					for (j = 0; j < img_mcu_y; ++j)
						for (i = 0; i < img_mcu_x; ++i)
						{
							for (k = 0; k < scan_n; ++k)
							{
								var n = order[k];
								for (y = 0; y < img_comp[n].v; ++y)
									for (x = 0; x < img_comp[n].h; ++x)
									{
										var x2 = (i * img_comp[n].h + x) * 8;
										var y2 = (j * img_comp[n].v + y) * 8;
										var ha = img_comp[n].ha;
										if (stbi__jpeg_decode_block(data, huff_dc[img_comp[n].hd], huff_ac[ha], fast_ac[ha], n,
												dequant[img_comp[n].tq]) == 0)
											return 0;
										idct_block_kernel(new FakePtr<byte>(img_comp[n].data,
												img_comp[n].w2 * y2 + x2), img_comp[n].w2,
											new FakePtr<short>(data));
									}
							}

							if (--todo <= 0)
							{
								if (code_bits < 24)
									stbi__grow_buffer_unsafe();
								if (!(marker >= 0xd0 && marker <= 0xd7))
									return 1;
								stbi__jpeg_reset();
							}
						}

					return 1;
				}
			}

			if (scan_n == 1)
			{
				var i = 0;
				var j = 0;
				var n = order[0];
				var w = (img_comp[n].x + 7) >> 3;
				var h = (img_comp[n].y + 7) >> 3;
				for (j = 0; j < h; ++j)
					for (i = 0; i < w; ++i)
					{
						var data = new FakePtr<short>(img_comp[n].coeff, 64 * (i + j * img_comp[n].coeff_w));
						if (spec_start == 0)
						{
							if (stbi__jpeg_decode_block_prog_dc(data, huff_dc[img_comp[n].hd], n) == 0)
								return 0;
						}
						else
						{
							var ha = img_comp[n].ha;
							if (stbi__jpeg_decode_block_prog_ac(data, huff_ac[ha], fast_ac[ha]) == 0)
								return 0;
						}

						if (--todo <= 0)
						{
							if (code_bits < 24)
								stbi__grow_buffer_unsafe();
							if (!(marker >= 0xd0 && marker <= 0xd7))
								return 1;
							stbi__jpeg_reset();
						}
					}

				return 1;
			}
			else
			{
				var i = 0;
				var j = 0;
				var k = 0;
				var x = 0;
				var y = 0;
				for (j = 0; j < img_mcu_y; ++j)
					for (i = 0; i < img_mcu_x; ++i)
					{
						for (k = 0; k < scan_n; ++k)
						{
							var n = order[k];
							for (y = 0; y < img_comp[n].v; ++y)
								for (x = 0; x < img_comp[n].h; ++x)
								{
									var x2 = i * img_comp[n].h + x;
									var y2 = j * img_comp[n].v + y;
									var data = new FakePtr<short>(img_comp[n].coeff, 64 * (x2 + y2 * img_comp[n].coeff_w));
									if (stbi__jpeg_decode_block_prog_dc(data, huff_dc[img_comp[n].hd], n) == 0)
										return 0;
								}
						}

						if (--todo <= 0)
						{
							if (code_bits < 24)
								stbi__grow_buffer_unsafe();
							if (!(marker >= 0xd0 && marker <= 0xd7))
								return 1;
							stbi__jpeg_reset();
						}
					}

				return 1;
			}
		}

		private static void stbi__jpeg_dequantize(FakePtr<short> data, ushort[] dequant)
		{
			var i = 0;
			for (i = 0; i < 64; ++i) data[i] *= (short)dequant[i];
		}

		private void stbi__jpeg_finish()
		{
			if (progressive != 0)
			{
				var i = 0;
				var j = 0;
				var n = 0;
				for (n = 0; n < img_n; ++n)
				{
					var w = (img_comp[n].x + 7) >> 3;
					var h = (img_comp[n].y + 7) >> 3;
					for (j = 0; j < h; ++j)
						for (i = 0; i < w; ++i)
						{
							var data = new FakePtr<short>(img_comp[n].coeff, 64 * (i + j * img_comp[n].coeff_w));
							stbi__jpeg_dequantize(data, dequant[img_comp[n].tq]);
							idct_block_kernel(new FakePtr<byte>(img_comp[n].data, img_comp[n].w2 * j * 8 + i * 8),
								img_comp[n].w2,
								data);
						}
				}
			}
		}

		private int stbi__process_marker(int m)
		{
			var L = 0;
			switch (m)
			{
				case 0xff:
					stbi__err(""expected marker"");
					break;
				case 0xDD:
					if (stbi__get16be() != 4)
						stbi__err(""bad DRI len"");
					restart_interval = stbi__get16be();
					return 1;
				case 0xDB:
					L = stbi__get16be() - 2;
					while (L > 0)
					{
						var q = (int)stbi__get8();
						var p = q >> 4;
						var sixteen = p != 0 ? 1 : 0;
						var t = q & 15;
						var i = 0;
						if (p != 0 && p != 1)
							stbi__err(""bad DQT type"");
						if (t > 3)
							stbi__err(""bad DQT table"");
						for (i = 0; i < 64; ++i)
							dequant[t][stbi__jpeg_dezigzag[i]] =
								(ushort)(sixteen != 0 ? stbi__get16be() : stbi__get8());
						L -= sixteen != 0 ? 129 : 65;
					}

					return L == 0 ? 1 : 0;
				case 0xC4:
					L = stbi__get16be() - 2;
					while (L > 0)
					{
						byte[] v;
						var sizes = new int[16];
						var i = 0;
						var n = 0;
						var q = (int)stbi__get8();
						var tc = q >> 4;
						var th = q & 15;
						if (tc > 1 || th > 3)
							stbi__err(""bad DHT header"");
						for (i = 0; i < 16; ++i)
						{
							sizes[i] = stbi__get8();
							n += sizes[i];
						}

						L -= 17;
						if (tc == 0)
						{
							if (stbi__build_huffman(huff_dc[th], sizes) == 0)
								return 0;
							v = huff_dc[th].values;
						}
						else
						{
							if (stbi__build_huffman(huff_ac[th], sizes) == 0)
								return 0;
							v = huff_ac[th].values;
						}

						for (i = 0; i < n; ++i) v[i] = stbi__get8();
						if (tc != 0)
							stbi__build_fast_ac(fast_ac[th], huff_ac[th]);
						L -= n;
					}

					return L == 0 ? 1 : 0;
			}

			if (m >= 0xE0 && m <= 0xEF || m == 0xFE)
			{
				L = stbi__get16be();
				if (L < 2)
				{
					if (m == 0xFE)
						stbi__err(""bad COM len"");
					else
						stbi__err(""bad APP len"");
				}

				L -= 2;
				if (m == 0xE0 && L >= 5)
				{
					var tag = new byte[5];
					tag[0] = (byte)'J';
					tag[1] = (byte)'F';
					tag[2] = (byte)'I';
					tag[3] = (byte)'F';
					tag[4] = (byte)'\0';
					var ok = 1;
					var i = 0;
					for (i = 0; i < 5; ++i)
						if (stbi__get8() != tag[i])
							ok = 0;
					L -= 5;
					if (ok != 0)
						jfif = 1;
				}
				else if (m == 0xEE && L >= 12)
				{
					var tag = new byte[6];
					tag[0] = (byte)'A';
					tag[1] = (byte)'d';
					tag[2] = (byte)'o';
					tag[3] = (byte)'b';
					tag[4] = (byte)'e';
					tag[5] = (byte)'\0';
					var ok = 1;
					var i = 0;
					for (i = 0; i < 6; ++i)
						if (stbi__get8() != tag[i])
							ok = 0;
					L -= 6;
					if (ok != 0)
					{
						stbi__get8();
						stbi__get16be();
						stbi__get16be();
						app14_color_transform = stbi__get8();
						L -= 6;
					}
				}

				stbi__skip(L);
				return 1;
			}

			return 0;
		}

		private int stbi__process_scan_header()
		{
			var i = 0;
			var Ls = stbi__get16be();
			scan_n = stbi__get8();
			if (scan_n < 1 || scan_n > 4 || scan_n > img_n)
				stbi__err(""bad SOS component count"");
			if (Ls != 6 + 2 * scan_n)
				stbi__err(""bad SOS len"");
			for (i = 0; i < scan_n; ++i)
			{
				var id = (int)stbi__get8();
				var which = 0;
				var q = (int)stbi__get8();
				for (which = 0; which < img_n; ++which)
					if (img_comp[which].id == id)
						break;
				if (which == img_n)
					return 0;
				img_comp[which].hd = q >> 4;
				if (img_comp[which].hd > 3)
					stbi__err(""bad DC huff"");
				img_comp[which].ha = q & 15;
				if (img_comp[which].ha > 3)
					stbi__err(""bad AC huff"");
				order[i] = which;
			}

			{
				var aa = 0;
				spec_start = stbi__get8();
				spec_end = stbi__get8();
				aa = stbi__get8();
				succ_high = aa >> 4;
				succ_low = aa & 15;
				if (progressive != 0)
				{
					if (spec_start > 63 || spec_end > 63 || spec_start > spec_end || succ_high > 13 || succ_low > 13)
						stbi__err(""bad SOS"");
				}
				else
				{
					if (spec_start != 0)
						stbi__err(""bad SOS"");
					if (succ_high != 0 || succ_low != 0)
						stbi__err(""bad SOS"");
					spec_end = 63;
				}
			}

			return 1;
		}

		private int stbi__free_jpeg_components(int ncomp, int why)
		{
			var i = 0;
			for (i = 0; i < ncomp; ++i)
			{
				if (img_comp[i].raw_data != null)
				{
					img_comp[i].raw_data = null;
					img_comp[i].data = FakePtr<byte>.Null;
				}

				if (img_comp[i].raw_coeff != null)
				{
					img_comp[i].raw_coeff = null;
					img_comp[i].coeff = FakePtr<short>.Null;
				}

				if (img_comp[i].linebuf != null) img_comp[i].linebuf = null;
			}

			return why;
		}

		private int stbi__process_frame_header(int scan)
		{
			var Lf = 0;
			var p = 0;
			var i = 0;
			var q = 0;
			var h_max = 1;
			var v_max = 1;
			var c = 0;
			Lf = stbi__get16be();
			if (Lf < 11)
				stbi__err(""bad SOF len"");
			p = stbi__get8();
			if (p != 8)
				stbi__err(""only 8-bit"");
			img_y = stbi__get16be();
			if (img_y == 0)
				stbi__err(""no header height"");
			img_x = stbi__get16be();
			if (img_x == 0)
				stbi__err(""0 width"");
			c = stbi__get8();
			if (c != 3 && c != 1 && c != 4)
				stbi__err(""bad component count"");
			img_n = c;
			for (i = 0; i < c; ++i)
			{
				img_comp[i].data = FakePtr<byte>.Null;
				img_comp[i].linebuf = null;
			}

			if (Lf != 8 + 3 * img_n)
				stbi__err(""bad SOF len"");
			rgb = 0;
			for (i = 0; i < img_n; ++i)
			{
				var rgb = new byte[3];
				rgb[0] = (byte)'R';
				rgb[1] = (byte)'G';
				rgb[2] = (byte)'B';
				img_comp[i].id = stbi__get8();
				if (img_n == 3 && img_comp[i].id == rgb[i])
					++this.rgb;
				q = stbi__get8();
				img_comp[i].h = q >> 4;
				if (img_comp[i].h == 0 || img_comp[i].h > 4)
					stbi__err(""bad H"");
				img_comp[i].v = q & 15;
				if (img_comp[i].v == 0 || img_comp[i].v > 4)
					stbi__err(""bad V"");
				img_comp[i].tq = stbi__get8();
				if (img_comp[i].tq > 3)
					stbi__err(""bad TQ"");
			}

			if (scan != STBI__SCAN_load)
				return 1;
			for (i = 0; i < img_n; ++i)
			{
				if (img_comp[i].h > h_max)
					h_max = img_comp[i].h;
				if (img_comp[i].v > v_max)
					v_max = img_comp[i].v;
			}

			img_h_max = h_max;
			img_v_max = v_max;
			img_mcu_w = h_max * 8;
			img_mcu_h = v_max * 8;
			img_mcu_x = (img_x + img_mcu_w - 1) / img_mcu_w;
			img_mcu_y = (img_y + img_mcu_h - 1) / img_mcu_h;
			for (i = 0; i < img_n; ++i)
			{
				img_comp[i].x = (img_x * img_comp[i].h + h_max - 1) / h_max;
				img_comp[i].y = (img_y * img_comp[i].v + v_max - 1) / v_max;
				img_comp[i].w2 = img_mcu_x * img_comp[i].h * 8;
				img_comp[i].h2 = img_mcu_y * img_comp[i].v * 8;
				img_comp[i].coeff = FakePtr<short>.Null;
				img_comp[i].raw_coeff = null;
				img_comp[i].linebuf = null;
				img_comp[i].raw_data = new byte[img_comp[i].w2 * img_comp[i].h2 + 15];
				img_comp[i].data = new FakePtr<byte>(img_comp[i].raw_data);
				if (progressive != 0)
				{
					img_comp[i].coeff_w = img_comp[i].w2 / 8;
					img_comp[i].coeff_h = img_comp[i].h2 / 8;
					img_comp[i].raw_coeff = new short[img_comp[i].w2 * img_comp[i].h2 + 15];
					img_comp[i].coeff = new FakePtr<short>(img_comp[i].raw_coeff);
				}
			}

			return 1;
		}

		private bool stbi__decode_jpeg_header(int scan)
		{
			var m = 0;
			jfif = 0;
			app14_color_transform = -1;
			marker = 0xff;
			m = stbi__get_marker();
			if (!(m == 0xd8))
			{
				if (scan == STBI__SCAN_type)
					return false;
				stbi__err(""no SOI"");
			}

			if (scan == STBI__SCAN_type)
				return true;
			m = stbi__get_marker();
			while (!(m == 0xc0 || m == 0xc1 || m == 0xc2))
			{
				if (stbi__process_marker(m) == 0)
					return false;
				m = stbi__get_marker();
				while (m == 0xff)
				{
					if (stbi__at_eof())
						stbi__err(""no SOF"");
					m = stbi__get_marker();
				}
			}

			progressive = m == 0xc2 ? 1 : 0;
			if (stbi__process_frame_header(scan) == 0)
				return false;
			return true;
		}

		private int stbi__decode_jpeg_image()
		{
			var m = 0;
			for (m = 0; m < 4; m++)
			{
				img_comp[m].raw_data = null;
				img_comp[m].raw_coeff = null;
			}

			restart_interval = 0;
			if (!stbi__decode_jpeg_header(STBI__SCAN_load))
				return 0;
			m = stbi__get_marker();
			while (!(m == 0xd9))
			{
				if (m == 0xda)
				{
					if (stbi__process_scan_header() == 0)
						return 0;
					if (stbi__parse_entropy_coded_data() == 0)
						return 0;
					if (marker == 0xff)
						while (!stbi__at_eof())
						{
							var x = (int)stbi__get8();
							if (x == 255)
							{
								marker = stbi__get8();
								break;
							}
						}
				}
				else if (m == 0xdc)
				{
					var Ld = stbi__get16be();
					var NL = (uint)stbi__get16be();
					if (Ld != 4)
						stbi__err(""bad DNL len"");
					if (NL != img_y)
						stbi__err(""bad DNL height"");
				}
				else
				{
					if (stbi__process_marker(m) == 0)
						return 0;
				}

				m = stbi__get_marker();
			}

			if (progressive != 0)
				stbi__jpeg_finish();
			return 1;
		}

		private static FakePtr<byte> resample_row_1(FakePtr<byte> _out_, FakePtr<byte> in_near, FakePtr<byte> in_far,
			int w, int hs)
		{
			return in_near;
		}

		private static FakePtr<byte> stbi__resample_row_v_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			for (i = 0; i < w; ++i) _out_[i] = (byte)((3 * in_near[i] + in_far[i] + 2) >> 2);
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_h_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var input = in_near;
			if (w == 1)
			{
				_out_[0] = _out_[1] = input[0];
				return _out_;
			}

			_out_[0] = input[0];
			_out_[1] = (byte)((input[0] * 3 + input[1] + 2) >> 2);
			for (i = 1; i < w - 1; ++i)
			{
				var n = 3 * input[i] + 2;
				_out_[i * 2 + 0] = (byte)((n + input[i - 1]) >> 2);
				_out_[i * 2 + 1] = (byte)((n + input[i + 1]) >> 2);
			}

			_out_[i * 2 + 0] = (byte)((input[w - 2] * 3 + input[w - 1] + 2) >> 2);
			_out_[i * 2 + 1] = input[w - 1];
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_hv_2(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var t0 = 0;
			var t1 = 0;
			if (w == 1)
			{
				_out_[0] = _out_[1] = (byte)((3 * in_near[0] + in_far[0] + 2) >> 2);
				return _out_;
			}

			t1 = 3 * in_near[0] + in_far[0];
			_out_[0] = (byte)((t1 + 2) >> 2);
			for (i = 1; i < w; ++i)
			{
				t0 = t1;
				t1 = 3 * in_near[i] + in_far[i];
				_out_[i * 2 - 1] = (byte)((3 * t0 + t1 + 8) >> 4);
				_out_[i * 2] = (byte)((3 * t1 + t0 + 8) >> 4);
			}

			_out_[w * 2 - 1] = (byte)((t1 + 2) >> 2);
			return _out_;
		}

		private static FakePtr<byte> stbi__resample_row_generic(FakePtr<byte> _out_, FakePtr<byte> in_near,
			FakePtr<byte> in_far, int w, int hs)
		{
			var i = 0;
			var j = 0;
			for (i = 0; i < w; ++i)
				for (j = 0; j < hs; ++j)
					_out_[i * hs + j] = in_near[i];
			return _out_;
		}

		private static void stbi__YCbCr_to_RGB_row(FakePtr<byte> _out_, FakePtr<byte> y, FakePtr<byte> pcb,
			FakePtr<byte> pcr, int count, int step)
		{
			var i = 0;
			for (i = 0; i < count; ++i)
			{
				var y_fixed = (y[i] << 20) + (1 << 19);
				var r = 0;
				var g = 0;
				var b = 0;
				var cr = pcr[i] - 128;
				var cb = pcb[i] - 128;
				r = y_fixed + cr * ((int)(1.40200f * 4096.0f + 0.5f) << 8);
				g = (int)(y_fixed + cr * -((int)(0.71414f * 4096.0f + 0.5f) << 8) +
						   ((cb * -((int)(0.34414f * 4096.0f + 0.5f) << 8)) & 0xffff0000));
				b = y_fixed + cb * ((int)(1.77200f * 4096.0f + 0.5f) << 8);
				r >>= 20;
				g >>= 20;
				b >>= 20;

				_out_[0] = stbi__clamp(r);
				_out_[1] = stbi__clamp(g);
				_out_[2] = stbi__clamp(b);
				_out_[3] = 255;
				_out_ += step;
			}
		}

		private void stbi__setup_jpeg()
		{
			idct_block_kernel = stbi__idct_block;
			YCbCr_to_RGB_kernel = stbi__YCbCr_to_RGB_row;
			resample_row_hv_2_kernel = stbi__resample_row_hv_2;
		}

		private void stbi__cleanup_jpeg()
		{
			stbi__free_jpeg_components(img_n, 0);
		}

		private static byte stbi__blinn_8x8(byte x, byte y)
		{
			var t = (uint)(x * y + 128);
			return (byte)((t + (t >> 8)) >> 8);
		}

		private byte[] load_jpeg_image(out int out_x, out int out_y, out int comp, int req_comp)
		{
			out_x = out_y = comp = 0;

			var n = 0;
			var decode_n = 0;
			var is_rgb = 0;
			img_n = 0;
			if (req_comp < 0 || req_comp > 4)
				stbi__err(""bad req_comp"");
			if (stbi__decode_jpeg_image() == 0)
			{
				stbi__cleanup_jpeg();
				return null;
			}

			n = req_comp != 0 ? req_comp : img_n >= 3 ? 3 : 1;
			is_rgb = img_n == 3 && (rgb == 3 || app14_color_transform == 0 && jfif == 0) ? 1 : 0;
			if (img_n == 3 && n < 3 && is_rgb == 0)
				decode_n = 1;
			else
				decode_n = img_n;
			{
				var k = 0;
				uint i = 0;
				uint j = 0;
				byte[] output;
				var coutput = new FakePtr<byte>[4];
				coutput[0] = FakePtr<byte>.Null;
				coutput[1] = FakePtr<byte>.Null;
				coutput[2] = FakePtr<byte>.Null;
				coutput[3] = FakePtr<byte>.Null;
				var res_comp = new stbi__resample[4];
				for (var kkk = 0; kkk < res_comp.Length; ++kkk)
					res_comp[kkk] = new stbi__resample();
				for (k = 0; k < decode_n; ++k)
				{
					var r = res_comp[k];
					img_comp[k].linebuf = new byte[img_x + 3];
					r.hs = img_h_max / img_comp[k].h;
					r.vs = img_v_max / img_comp[k].v;
					r.ystep = r.vs >> 1;
					r.w_lores = (img_x + r.hs - 1) / r.hs;
					r.ypos = 0;
					r.line0 = r.line1 = img_comp[k].data;
					if (r.hs == 1 && r.vs == 1)
						r.resample = resample_row_1;
					else if (r.hs == 1 && r.vs == 2)
						r.resample = stbi__resample_row_v_2;
					else if (r.hs == 2 && r.vs == 1)
						r.resample = stbi__resample_row_h_2;
					else if (r.hs == 2 && r.vs == 2)
						r.resample = resample_row_hv_2_kernel;
					else
						r.resample = stbi__resample_row_generic;
				}

				output = new byte[n * img_x * img_y];
				var ptr = new FakePtr<byte>(output);
				for (j = (uint)0; j < img_y; ++j)
				{
					var _out_ = ptr + n * img_x * j;
					for (k = 0; k < decode_n; ++k)
					{
						var r = res_comp[k];
						var y_bot = r.ystep >= r.vs >> 1 ? 1 : 0;
						coutput[k] = r.resample(new FakePtr<byte>(img_comp[k].linebuf),
							y_bot != 0 ? r.line1 : r.line0,
							y_bot != 0 ? r.line0 : r.line1,
							r.w_lores, r.hs);
						if (++r.ystep >= r.vs)
						{
							r.ystep = 0;
							r.line0 = r.line1;
							if (++r.ypos < img_comp[k].y)
								r.line1 += img_comp[k].w2;
						}
					}

					if (n >= 3)
					{
						var y = coutput[0];
						if (img_n == 3)
						{
							if (is_rgb != 0)
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_[0] = y[i];
									_out_[1] = coutput[1][i];
									_out_[2] = coutput[2][i];
									_out_[3] = 255;
									_out_ += n;
								}
							else
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
						}
						else if (img_n == 4)
						{
							if (app14_color_transform == 0)
							{
								for (i = (uint)0; i < img_x; ++i)
								{
									var m = coutput[3][i];
									_out_[0] = stbi__blinn_8x8(coutput[0][i], m);
									_out_[1] = stbi__blinn_8x8(coutput[1][i], m);
									_out_[2] = stbi__blinn_8x8(coutput[2][i], m);
									_out_[3] = 255;
									_out_ += n;
								}
							}
							else if (app14_color_transform == 2)
							{
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
								for (i = (uint)0; i < img_x; ++i)
								{
									var m = coutput[3][i];
									_out_[0] = stbi__blinn_8x8((byte)(255 - _out_[0]), m);
									_out_[1] = stbi__blinn_8x8((byte)(255 - _out_[1]), m);
									_out_[2] = stbi__blinn_8x8((byte)(255 - _out_[2]), m);
									_out_ += n;
								}
							}
							else
							{
								YCbCr_to_RGB_kernel(_out_, y, coutput[1], coutput[2], img_x, n);
							}
						}
						else
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								_out_[0] = _out_[1] = _out_[2] = y[i];
								_out_[3] = 255;
								_out_ += n;
							}
						}
					}
					else
					{
						if (is_rgb != 0)
						{
							if (n == 1)
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_.Value =
										Conversion.stbi__compute_y(coutput[0][i], coutput[1][i], coutput[2][i]);
									_out_++;
								}
							else
								for (i = (uint)0; i < img_x; ++i, _out_ += 2)
								{
									_out_[0] = Conversion.stbi__compute_y(coutput[0][i], coutput[1][i], coutput[2][i]);
									_out_[1] = 255;
								}
						}
						else if (img_n == 4 && app14_color_transform == 0)
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								var m = coutput[3][i];
								var r = stbi__blinn_8x8(coutput[0][i], m);
								var g = stbi__blinn_8x8(coutput[1][i], m);
								var b = stbi__blinn_8x8(coutput[2][i], m);
								_out_[0] = Conversion.stbi__compute_y(r, g, b);
								_out_[1] = 255;
								_out_ += n;
							}
						}
						else if (img_n == 4 && app14_color_transform == 2)
						{
							for (i = (uint)0; i < img_x; ++i)
							{
								_out_[0] = stbi__blinn_8x8((byte)(255 - coutput[0][i]), coutput[3][i]);
								_out_[1] = 255;
								_out_ += n;
							}
						}
						else
						{
							var y = coutput[0];
							if (n == 1)
								for (i = (uint)0; i < img_x; ++i)
									_out_[i] = y[i];
							else
								for (i = (uint)0; i < img_x; ++i)
								{
									_out_.Value = y[i];
									_out_++;
									_out_.Value = 255;
									_out_++;
								}
						}
					}
				}

				stbi__cleanup_jpeg();
				out_x = img_x;
				out_y = img_y;
				comp = img_n >= 3 ? 3 : 1;
				return output;
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			stbi__setup_jpeg();

			int x, y, comp;
			var req_comp = requiredComponents == null ? 0 : (int)requiredComponents.Value;
			var result = load_jpeg_image(out x, out y, out comp, req_comp);

			return new ImageResult
			{
				Width = x,
				Height = y,
				SourceComponents = (ColorComponents)comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)comp,
				BitsPerChannel = 8,
				Data = result
			};
		}

		public static bool Test(Stream stream)
		{
			var decoder = new JpgDecoder(stream);
			decoder.stbi__setup_jpeg();
			var r = decoder.stbi__decode_jpeg_header(STBI__SCAN_type);
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new JpgDecoder(stream);

			var r = decoder.stbi__decode_jpeg_header(STBI__SCAN_header);
			stream.Rewind();
			if (!r) return null;

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = decoder.img_n >= 3 ? ColorComponents.RedGreenBlue : ColorComponents.Grey,
				BitsPerChannel = 8
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new JpgDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
namespace StbImageSharp.Utility
{
	internal static class MathExtensions
	{
		public static int stbi__bitreverse16(int n)
		{
			n = (int)(((n & 0xAAAA) >> 1) | ((n & 0x5555) << 1));
			n = (int)(((n & 0xCCCC) >> 2) | ((n & 0x3333) << 2));
			n = (int)(((n & 0xF0F0) >> 4) | ((n & 0x0F0F) << 4));
			n = (int)(((n & 0xFF00) >> 8) | ((n & 0x00FF) << 8));
			return (int)(n);
		}

		public static int stbi__bit_reverse(int v, int bits)
		{
			return (int)(stbi__bitreverse16((int)(v)) >> (16 - bits));
		}

		public static uint _lrotl(uint x, int y)
		{
			return (x << y) | (x >> (32 - y));
		}

		public static int ToReqComp(this ColorComponents? requiredComponents)
		{
			return requiredComponents != null ? (int)requiredComponents.Value : 0;
		}
	}
}
using System;
using System.IO;
using System.Runtime.InteropServices;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class PngDecoder : Decoder
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct stbi__pngchunk
		{
			public uint length;
			public uint type;
		}

		private const int STBI__F_none = 0;
		private const int STBI__F_sub = 1;
		private const int STBI__F_up = 2;
		private const int STBI__F_avg = 3;
		private const int STBI__F_paeth = 4;
		private const int STBI__F_avg_first = 5;
		private const int STBI__F_paeth_first = 6;

		private static readonly byte[] first_row_filter =
			{STBI__F_none, STBI__F_sub, STBI__F_none, STBI__F_avg_first, STBI__F_paeth_first};

		private static readonly byte[] stbi__depth_scale_table = { 0, 0xff, 0x55, 0, 0x11, 0, 0, 0, 0x01 };
		private static readonly byte[] png_sig = { 137, 80, 78, 71, 13, 10, 26, 10 };

		protected int img_out_n;

		private int stbi__unpremultiply_on_load;

		private int stbi__de_iphone_flag;

		private byte[] idata;
		private byte[] expanded;
		private byte[] _out_;
		private int depth;

		private PngDecoder(Stream stream) : base(stream)
		{
		}

		private stbi__pngchunk stbi__get_chunk_header()
		{
			var c = new stbi__pngchunk();
			c.length = stbi__get32be();
			c.type = stbi__get32be();
			return c;
		}

		private static bool stbi__check_png_header(Stream input)
		{
			var i = 0;
			for (i = 0; i < 8; ++i)
				if (input.ReadByte() != png_sig[i])
					return false;

			return true;
		}

		private static int stbi__paeth(int a, int b, int c)
		{
			var p = a + b - c;
			var pa = Math.Abs(p - a);
			var pb = Math.Abs(p - b);
			var pc = Math.Abs(p - c);
			if (pa <= pb && pa <= pc)
				return a;
			if (pb <= pc)
				return b;
			return c;
		}

		private int stbi__create_png_image_raw(FakePtr<byte> raw, uint raw_len, int out_n, uint x, uint y, int depth,
			int color)
		{
			var bytes = depth == 16 ? 2 : 1;
			uint i = 0;
			uint j = 0;
			var stride = (uint)(x * out_n * bytes);
			uint img_len = 0;
			uint img_width_bytes = 0;
			var k = 0;
			var output_bytes = out_n * bytes;
			var filter_bytes = img_n * bytes;
			var width = (int)x;
			_out_ = new byte[x * y * output_bytes];
			img_width_bytes = (uint)((img_n * x * depth + 7) >> 3);
			img_len = (img_width_bytes + 1) * y;
			if (raw_len < img_len)
				stbi__err(""not enough pixels"");
			var ptr = new FakePtr<byte>(_out_);
			for (j = (uint)0; j < y; ++j)
			{
				var cur = ptr + stride * j;
				FakePtr<byte> prior;
				var filter = (int)raw.Value;
				raw++;
				if (filter > 4)
					stbi__err(""invalid filter"");
				if (depth < 8)
				{
					cur += x * out_n - img_width_bytes;
					filter_bytes = 1;
					width = (int)img_width_bytes;
				}

				prior = cur - stride;
				if (j == 0)
					filter = first_row_filter[filter];
				for (k = 0; k < filter_bytes; ++k)
					switch (filter)
					{
						case STBI__F_none:
							cur[k] = raw[k];
							break;
						case STBI__F_sub:
							cur[k] = raw[k];
							break;
						case STBI__F_up:
							cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							cur[k] = (byte)((raw[k] + (prior[k] >> 1)) & 255);
							break;
						case STBI__F_paeth:
							cur[k] = (byte)((raw[k] + stbi__paeth(0, prior[k], 0)) & 255);
							break;
						case STBI__F_avg_first:
							cur[k] = raw[k];
							break;
						case STBI__F_paeth_first:
							cur[k] = raw[k];
							break;
					}

				if (depth == 8)
				{
					if (img_n != out_n)
						cur[img_n] = 255;
					raw += img_n;
					cur += out_n;
					prior += out_n;
				}
				else if (depth == 16)
				{
					if (img_n != out_n)
					{
						cur[filter_bytes] = 255;
						cur[filter_bytes + 1] = 255;
					}

					raw += filter_bytes;
					cur += output_bytes;
					prior += output_bytes;
				}
				else
				{
					raw += 1;
					cur += 1;
					prior += 1;
				}

				if (depth < 8 || img_n == out_n)
				{
					var nk = (width - 1) * filter_bytes;
					switch (filter)
					{
						case STBI__F_none:
							cur.memcpy(raw, nk);
							break;
						case STBI__F_sub:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + cur[k - filter_bytes]) & 255);
							break;
						case STBI__F_up:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + ((prior[k] + cur[k - filter_bytes]) >> 1)) & 255);
							break;
						case STBI__F_paeth:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - filter_bytes], prior[k],
													  prior[k - filter_bytes])) & 255);
							break;
						case STBI__F_avg_first:
							for (k = 0; k < nk; ++k) cur[k] = (byte)((raw[k] + (cur[k - filter_bytes] >> 1)) & 255);
							break;
						case STBI__F_paeth_first:
							for (k = 0; k < nk; ++k)
								cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - filter_bytes], 0, 0)) & 255);
							break;
					}

					raw += nk;
				}
				else
				{
					switch (filter)
					{
						case STBI__F_none:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = raw[k];
							break;
						case STBI__F_sub:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + cur[k - output_bytes]) & 255);
							break;
						case STBI__F_up:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + prior[k]) & 255);
							break;
						case STBI__F_avg:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + ((prior[k] + cur[k - output_bytes]) >> 1)) & 255);
							break;
						case STBI__F_paeth:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - output_bytes], prior[k],
														  prior[k - output_bytes])) & 255);
							break;
						case STBI__F_avg_first:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + (cur[k - output_bytes] >> 1)) & 255);
							break;
						case STBI__F_paeth_first:
							for (i = x - 1;
								i >= 1;
								--i, cur[filter_bytes] = (byte)255, raw += filter_bytes, cur += output_bytes, prior +=
									output_bytes)
								for (k = 0; k < filter_bytes; ++k)
									cur[k] = (byte)((raw[k] + stbi__paeth(cur[k - output_bytes], 0, 0)) & 255);
							break;
					}

					if (depth == 16)
					{
						cur = ptr + stride * j;
						for (i = (uint)0; i < x; ++i, cur += output_bytes) cur[filter_bytes + 1] = 255;
					}
				}
			}

			if (depth < 8)
				for (j = (uint)0; j < y; ++j)
				{
					var cur = ptr + stride * j;
					var _in_ = ptr + stride * j + x * out_n - img_width_bytes;
					var scale = (byte)(color == 0 ? stbi__depth_scale_table[depth] : 1);
					if (depth == 4)
					{
						for (k = (int)(x * img_n); k >= 2; k -= 2, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 4)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x0f)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 4)));
					}
					else if (depth == 2)
					{
						for (k = (int)(x * img_n); k >= 4; k -= 4, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 6)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x03)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x03)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x03)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 6)));
						if (k > 1)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x03)));
						if (k > 2)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x03)));
					}
					else if (depth == 1)
					{
						for (k = (int)(x * img_n); k >= 8; k -= 8, ++_in_)
						{
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 7)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 6) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 5) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 3) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x01)));
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 1) & 0x01)));
							cur.SetAndIncrease((byte)(scale * (_in_.Value & 0x01)));
						}

						if (k > 0)
							cur.SetAndIncrease((byte)(scale * (_in_.Value >> 7)));
						if (k > 1)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 6) & 0x01)));
						if (k > 2)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 5) & 0x01)));
						if (k > 3)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 4) & 0x01)));
						if (k > 4)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 3) & 0x01)));
						if (k > 5)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 2) & 0x01)));
						if (k > 6)
							cur.SetAndIncrease((byte)(scale * ((_in_.Value >> 1) & 0x01)));
					}

					if (img_n != out_n)
					{
						var q = 0;
						cur = ptr + stride * j;
						if (img_n == 1)
							for (q = (int)(x - 1); q >= 0; --q)
							{
								cur[q * 2 + 1] = 255;
								cur[q * 2 + 0] = cur[q];
							}
						else
							for (q = (int)(x - 1); q >= 0; --q)
							{
								cur[q * 4 + 3] = 255;
								cur[q * 4 + 2] = cur[q * 3 + 2];
								cur[q * 4 + 1] = cur[q * 3 + 1];
								cur[q * 4 + 0] = cur[q * 3 + 0];
							}
					}
				}
			else if (depth == 16)
				throw new NotImplementedException();
			/*				FakePtr<byte> cur = ptr;
							ushort* cur16 = (ushort*)(cur);
							for (i = (uint)(0); (i) < (x * y * out_n); ++i, cur16++, cur += 2)
							{
								*cur16 = (ushort)((cur[0] << 8) | cur[1]);
							}*/

			return 1;
		}

		private int stbi__create_png_image(FakePtr<byte> image_data, uint image_data_len, int out_n, int depth,
			int color, int interlaced)
		{
			var bytes = depth == 16 ? 2 : 1;
			var out_bytes = out_n * bytes;
			var p = 0;
			if (interlaced == 0)
				return stbi__create_png_image_raw(image_data, image_data_len, out_n, (uint)img_x, (uint)img_y, depth,
					color);
			var final = new byte[img_x * img_y * out_bytes];
			var xorig = new int[7];
			var yorig = new int[7];
			var xspc = new int[7];
			var yspc = new int[7];

			for (p = 0; p < 7; ++p)
			{
				xorig[0] = 0;
				xorig[1] = 4;
				xorig[2] = 0;
				xorig[3] = 2;
				xorig[4] = 0;
				xorig[5] = 1;
				xorig[6] = 0;

				yorig[0] = 0;
				yorig[1] = 0;
				yorig[2] = 4;
				yorig[3] = 0;
				yorig[4] = 2;
				yorig[5] = 0;
				yorig[6] = 1;

				xspc[0] = 8;
				xspc[1] = 8;
				xspc[2] = 4;
				xspc[3] = 4;
				xspc[4] = 2;
				xspc[5] = 2;
				xspc[6] = 1;

				yspc[0] = 8;
				yspc[1] = 8;
				yspc[2] = 8;
				yspc[3] = 4;
				yspc[4] = 4;
				yspc[5] = 2;
				yspc[6] = 2;
				var i = 0;
				var j = 0;
				var x = 0;
				var y = 0;
				x = (img_x - xorig[p] + xspc[p] - 1) / xspc[p];
				y = (img_y - yorig[p] + yspc[p] - 1) / yspc[p];
				if (x != 0 && y != 0)
				{
					var img_len = (uint)((((img_n * x * depth + 7) >> 3) + 1) * y);
					if (stbi__create_png_image_raw(image_data, image_data_len, out_n, (uint)x, (uint)y, depth,
							color) == 0) return 0;

					var finalPtr = new FakePtr<byte>(final);
					var outPtr = new FakePtr<byte>(_out_);
					for (j = 0; j < y; ++j)
						for (i = 0; i < x; ++i)
						{
							var out_y = j * yspc[p] + yorig[p];
							var out_x = i * xspc[p] + xorig[p];
							(finalPtr + out_y * img_x * out_bytes + out_x * out_bytes).memcpy(
								outPtr + (j * x + i) * out_bytes,
								out_bytes);
						}

					image_data += img_len;
					image_data_len -= img_len;
				}
			}

			_out_ = final;
			return 1;
		}

		private int stbi__compute_transparency(byte[] tc, int out_n)
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var p = new FakePtr<byte>(_out_);
			if (out_n == 2)
				for (i = (uint)0; i < pixel_count; ++i)
				{
					p[1] = (byte)(p[0] == tc[0] ? 0 : 255);
					p += 2;
				}
			else
				for (i = (uint)0; i < pixel_count; ++i)
				{
					if (p[0] == tc[0] && p[1] == tc[1] && p[2] == tc[2])
						p[3] = 0;
					p += 4;
				}

			return 1;
		}

		private int stbi__compute_transparency16(ushort[] tc, int out_n)
		{
			throw new NotImplementedException();

			/*			uint i = 0;
						uint pixel_count = (uint)(img_x * img_y);
						FakePtr<ushort> p = new FakePtr<ushort>(_out_);
						if ((out_n) == (2))
						{
							for (i = (uint)(0); (i) < (pixel_count); ++i)
							{
								p[1] = (ushort)((p[0]) == (tc[0]) ? 0 : 65535);
								p += 2;
							}
						}
						else
						{
							for (i = (uint)(0); (i) < (pixel_count); ++i)
							{
								if ((((p[0]) == (tc[0])) && ((p[1]) == (tc[1]))) && ((p[2]) == (tc[2])))
									p[3] = (ushort)(0);
								p += 4;
							}
						}

						return (int)(1);*/
		}

		private int stbi__expand_png_palette(byte[] palette, int len, int pal_img_n)
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var orig = _out_;
			_out_ = new byte[pixel_count * pal_img_n];
			var p = new FakePtr<byte>(_out_);
			if (pal_img_n == 3)
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var n = orig[i] * 4;
					p[0] = palette[n];
					p[1] = palette[n + 1];
					p[2] = palette[n + 2];
					p += 3;
				}
			else
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var n = orig[i] * 4;
					p[0] = palette[n];
					p[1] = palette[n + 1];
					p[2] = palette[n + 2];
					p[3] = palette[n + 3];
					p += 4;
				}

			return 1;
		}

		private void stbi_set_unpremultiply_on_load(int flag_true_if_should_unpremultiply)
		{
			stbi__unpremultiply_on_load = flag_true_if_should_unpremultiply;
		}

		private void stbi_convert_iphone_png_to_rgb(int flag_true_if_should_convert)
		{
			stbi__de_iphone_flag = flag_true_if_should_convert;
		}

		private void stbi__de_iphone()
		{
			uint i = 0;
			var pixel_count = (uint)(img_x * img_y);
			var p = new FakePtr<byte>(_out_);
			if (img_out_n == 3)
			{
				for (i = (uint)0; i < pixel_count; ++i)
				{
					var t = p[0];
					p[0] = p[2];
					p[2] = t;
					p += 3;
				}
			}
			else
			{
				if (stbi__unpremultiply_on_load != 0)
					for (i = (uint)0; i < pixel_count; ++i)
					{
						var a = p[3];
						var t = p[0];
						if (a != 0)
						{
							var half = (byte)(a / 2);
							p[0] = (byte)((p[2] * 255 + half) / a);
							p[1] = (byte)((p[1] * 255 + half) / a);
							p[2] = (byte)((t * 255 + half) / a);
						}
						else
						{
							p[0] = p[2];
							p[2] = t;
						}

						p += 4;
					}
				else
					for (i = (uint)0; i < pixel_count; ++i)
					{
						var t = p[0];
						p[0] = p[2];
						p[2] = t;
						p += 4;
					}
			}
		}

		private int stbi__parse_png_file(int scan, int req_comp)
		{
			var palette = new byte[1024];
			var pal_img_n = (byte)0;
			var has_trans = (byte)0;
			var tc = new byte[3];
			tc[0] = 0;

			var tc16 = new ushort[3];
			var ioff = 0;
			var idata_limit = 0;
			uint i = 0;
			var pal_len = (uint)0;
			var first = 1;
			var k = 0;
			var interlace = 0;
			var color = 0;
			var is_iphone = 0;
			expanded = null;
			idata = null;
			_out_ = null;
			if (!stbi__check_png_header(Stream))
				return 0;
			if (scan == STBI__SCAN_type)
				return 1;
			for (; ; )
			{
				var c = stbi__get_chunk_header();
				switch (c.type)
				{
					case ((uint)'C' << 24) + ((uint)'g' << 16) + ((uint)'B' << 8) + 'I':
						is_iphone = 1;
						stbi__skip((int)c.length);
						break;
					case ((uint)'I' << 24) + ((uint)'H' << 16) + ((uint)'D' << 8) + 'R':
					{
						var comp = 0;
						var filter = 0;
						if (first == 0)
							stbi__err(""multiple IHDR"");
						first = 0;
						if (c.length != 13)
							stbi__err(""bad IHDR len"");
						img_x = (int)stbi__get32be();
						if (img_x > 1 << 24)
							stbi__err(""too large"");
						img_y = (int)stbi__get32be();
						if (img_y > 1 << 24)
							stbi__err(""too large"");
						depth = stbi__get8();
						if (depth != 1 && depth != 2 && depth != 4 && depth != 8 && depth != 16)
							stbi__err(""1/2/4/8/16-bit only"");
						color = stbi__get8();
						if (color > 6)
							stbi__err(""bad ctype"");
						if (color == 3 && depth == 16)
							stbi__err(""bad ctype"");
						if (color == 3)
							pal_img_n = 3;
						else if ((color & 1) != 0)
							stbi__err(""bad ctype"");
						comp = stbi__get8();
						if (comp != 0)
							stbi__err(""bad comp method"");
						filter = stbi__get8();
						if (filter != 0)
							stbi__err(""bad filter method"");
						interlace = stbi__get8();
						if (interlace > 1)
							stbi__err(""bad interlace method"");
						if (img_x == 0 || img_y == 0)
							stbi__err(""0-pixel image"");
						if (pal_img_n == 0)
						{
							img_n = ((color & 2) != 0 ? 3 : 1) + ((color & 4) != 0 ? 1 : 0);
							if ((1 << 30) / img_x / img_n < img_y)
								stbi__err(""too large"");
							if (scan == STBI__SCAN_header)
								return 1;
						}
						else
						{
							img_n = 1;
							if ((1 << 30) / img_x / 4 < img_y)
								stbi__err(""too large"");
						}

						break;
					}
					case ((uint)'P' << 24) + ((uint)'L' << 16) + ((uint)'T' << 8) + 'E':
					{
						if (first != 0)
							stbi__err(""first not IHDR"");
						if (c.length > 256 * 3)
							stbi__err(""invalid PLTE"");
						pal_len = c.length / 3;
						if (pal_len * 3 != c.length)
							stbi__err(""invalid PLTE"");
						for (i = (uint)0; i < pal_len; ++i)
						{
							palette[i * 4 + 0] = stbi__get8();
							palette[i * 4 + 1] = stbi__get8();
							palette[i * 4 + 2] = stbi__get8();
							palette[i * 4 + 3] = 255;
						}

						break;
					}
					case ((uint)'t' << 24) + ((uint)'R' << 16) + ((uint)'N' << 8) + 'S':
					{
						if (first != 0)
							stbi__err(""first not IHDR"");
						if (idata != null)
							stbi__err(""tRNS after IDAT"");
						if (pal_img_n != 0)
						{
							if (scan == STBI__SCAN_header)
							{
								img_n = 4;
								return 1;
							}

							if (pal_len == 0)
								stbi__err(""tRNS before PLTE"");
							if (c.length > pal_len)
								stbi__err(""bad tRNS len"");
							pal_img_n = 4;
							for (i = (uint)0; i < c.length; ++i) palette[i * 4 + 3] = stbi__get8();
						}
						else
						{
							if ((img_n & 1) == 0)
								stbi__err(""tRNS with alpha"");
							if (c.length != (uint)img_n * 2)
								stbi__err(""bad tRNS len"");
							has_trans = 1;
							if (depth == 16)
								for (k = 0; k < img_n; ++k)
									tc16[k] = (ushort)stbi__get16be();
							else
								for (k = 0; k < img_n; ++k)
									tc[k] = (byte)((byte)(stbi__get16be() & 255) * stbi__depth_scale_table[depth]);
						}

						break;
					}
					case ((uint)'I' << 24) + ((uint)'D' << 16) + ((uint)'A' << 8) + 'T':
					{
						if (first != 0)
							stbi__err(""first not IHDR"");
						if (pal_img_n != 0 && pal_len == 0)
							stbi__err(""no PLTE"");
						if (scan == STBI__SCAN_header)
						{
							img_n = pal_img_n;
							return 1;
						}

						if ((int)(ioff + c.length) < ioff)
							return 0;
						if (ioff + c.length > idata_limit)
						{
							var idata_limit_old = (uint)idata_limit;
							if (idata_limit == 0)
								idata_limit = (int)(c.length > 4096 ? c.length : 4096);
							while (ioff + c.length > idata_limit) idata_limit *= 2;

							Array.Resize(ref idata, idata_limit);
						}

						if (!stbi__getn(idata, ioff, (int)c.length))
							stbi__err(""outofdata"");
						ioff += (int)c.length;
						break;
					}
					case ((uint)'I' << 24) + ((uint)'E' << 16) + ((uint)'N' << 8) + 'D':
					{
						var raw_len = 0;
						uint bpl = 0;
						if (first != 0)
							stbi__err(""first not IHDR"");
						if (scan != STBI__SCAN_load)
							return 1;
						if (idata == null)
							stbi__err(""no IDAT"");
						bpl = (uint)((img_x * depth + 7) / 8);
						raw_len = (int)(bpl * img_y * img_n + img_y);
						expanded = ZLib.stbi_zlib_decode_malloc_guesssize_headerflag(idata, ioff, raw_len, out raw_len,
							is_iphone != 0 ? 0 : 1);
						if (expanded == null)
							return 0;
						idata = null;
						if (req_comp == img_n + 1 && req_comp != 3 && pal_img_n == 0 || has_trans != 0)
							img_out_n = img_n + 1;
						else
							img_out_n = img_n;
						if (stbi__create_png_image(new FakePtr<byte>(expanded), (uint)raw_len, img_out_n, depth, color,
								interlace) == 0)
							return 0;
						if (has_trans != 0)
						{
							if (depth == 16)
							{
								if (stbi__compute_transparency16(tc16, img_out_n) == 0)
									return 0;
							}
							else
							{
								if (stbi__compute_transparency(tc, img_out_n) == 0)
									return 0;
							}
						}

						if (is_iphone != 0 && stbi__de_iphone_flag != 0 && img_out_n > 2)
							stbi__de_iphone();
						if (pal_img_n != 0)
						{
							img_n = pal_img_n;
							img_out_n = pal_img_n;
							if (req_comp >= 3)
								img_out_n = req_comp;
							if (stbi__expand_png_palette(palette, (int)pal_len, img_out_n) == 0)
								return 0;
						}
						else if (has_trans != 0)
						{
							++img_n;
						}

						expanded = null;
						return 1;
					}
					default:
						if (first != 0)
							stbi__err(""first not IHDR"");
						if ((c.type & (1 << 29)) == 0)
						{
							var invalid_chunk = c.type + "" PNG chunk not known"";
							stbi__err(invalid_chunk);
						}

						stbi__skip((int)c.length);
						break;
				}

				stbi__get32be();
			}
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			var req_comp = requiredComponents.ToReqComp();
			if (req_comp < 0 || req_comp > 4)
				stbi__err(""bad req_comp"");

			try
			{
				if (stbi__parse_png_file(STBI__SCAN_load, req_comp) == 0) stbi__err(""could not parse png"");

				var bits_per_channel = 8;
				if (depth < 8)
					bits_per_channel = 8;
				else
					bits_per_channel = depth;
				var result = _out_;
				_out_ = null;
				if (req_comp != 0 && req_comp != img_out_n)
				{
					if (bits_per_channel == 8)
						result = Conversion.stbi__convert_format(result, img_out_n, req_comp, (uint)img_x,
							(uint)img_y);
					else
						result = Conversion.stbi__convert_format16(result, img_out_n, req_comp, (uint)img_x,
							(uint)img_y);
					img_out_n = req_comp;
				}

				return new ImageResult
				{
					Width = img_x,
					Height = img_y,
					SourceComponents = (ColorComponents)img_n,
					ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)img_n,
					BitsPerChannel = bits_per_channel,
					Data = result
				};
			}
			finally
			{
				_out_ = null;
				expanded = null;
				idata = null;
			}
		}

		public static bool Test(Stream stream)
		{
			var r = stbi__check_png_header(stream);
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			var decoder = new PngDecoder(stream);
			var r = decoder.stbi__parse_png_file(STBI__SCAN_header, 0);
			stream.Rewind();

			if (r == 0) return null;

			return new ImageInfo
			{
				Width = decoder.img_x,
				Height = decoder.img_y,
				ColorComponents = (ColorComponents)decoder.img_n,
				BitsPerChannel = decoder.depth
			};
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new PngDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
using System;
using System.IO;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class PsdDecoder : Decoder
	{
		private PsdDecoder(Stream stream) : base(stream)
		{
		}

		private int stbi__psd_decode_rle(FakePtr<byte> p, int pixelCount)
		{
			var count = 0;
			var nleft = 0;
			var len = 0;
			count = 0;
			while ((nleft = pixelCount - count) > 0)
			{
				len = stbi__get8();
				if (len == 128)
				{
				}
				else if (len < 128)
				{
					len++;
					if (len > nleft)
						return 0;
					count += len;
					while (len != 0)
					{
						p.Value = stbi__get8();
						p += 4;
						len--;
					}
				}
				else if (len > 128)
				{
					byte val = 0;
					len = 257 - len;
					if (len > nleft)
						return 0;
					val = stbi__get8();
					count += len;
					while (len != 0)
					{
						p.Value = val;
						p += 4;
						len--;
					}
				}
			}

			return 1;
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents, int bpc)
		{
			var pixelCount = 0;
			var channelCount = 0;
			var compression = 0;
			var channel = 0;
			var i = 0;
			var bitdepth = 0;
			var w = 0;
			var h = 0;
			byte[] _out_;
			if (stbi__get32be() != 0x38425053)
				stbi__err(""not PSD"");
			if (stbi__get16be() != 1)
				stbi__err(""wrong version"");
			stbi__skip(6);
			channelCount = stbi__get16be();
			if (channelCount < 0 || channelCount > 16)
				stbi__err(""wrong channel count"");
			h = (int)stbi__get32be();
			w = (int)stbi__get32be();
			bitdepth = stbi__get16be();
			if (bitdepth != 8 && bitdepth != 16)
				stbi__err(""unsupported bit depth"");
			if (stbi__get16be() != 3)
				stbi__err(""wrong color format"");
			stbi__skip((int)stbi__get32be());
			stbi__skip((int)stbi__get32be());
			stbi__skip((int)stbi__get32be());
			compression = stbi__get16be();
			if (compression > 1)
				stbi__err(""bad compression"");

			var bits_per_channel = 8;
			if (compression == 0 && bitdepth == 16 && bpc == 16)
			{
				_out_ = new byte[8 * w * h];
				bits_per_channel = 16;
			}
			else
			{
				_out_ = new byte[4 * w * h];
			}

			pixelCount = w * h;

			var ptr = new FakePtr<byte>(_out_);
			if (compression != 0)
			{
				stbi__skip(h * channelCount * 2);
				for (channel = 0; channel < 4; channel++)
				{
					FakePtr<byte> p;
					p = ptr + channel;
					if (channel >= channelCount)
					{
						for (i = 0; i < pixelCount; i++, p += 4) p.Set((byte)(channel == 3 ? 255 : 0));
					}
					else
					{
						if (stbi__psd_decode_rle(p, pixelCount) == 0) stbi__err(""corrupt"");
					}
				}
			}
			else
			{
				for (channel = 0; channel < 4; channel++)
					if (channel >= channelCount)
					{
						if (bitdepth == 16 && bpc == 16)
							throw new NotImplementedException();
						/*							ushort* q = ((ushort*)(ptr)) + channel;
													ushort val = (ushort)((channel) == (3) ? 65535 : 0);
													for (i = (int)(0); (i) < (pixelCount); i++, q += 4)
													{
														*q = (ushort)(val);
													}*/

						var p = ptr + channel;
						var val = (byte)(channel == 3 ? 255 : 0);
						for (i = 0; i < pixelCount; i++, p += 4) p.Set(val);
					}
					else
					{
						if (bits_per_channel == 16)
							throw new NotImplementedException();
						/*							ushort* q = ((ushort*)(ptr)) + channel;
													for (i = (int)(0); (i) < (pixelCount); i++, q += 4)
													{
														*q = ((ushort)(stbi__get16be()));
													}*/

						var p = ptr + channel;
						if (bitdepth == 16)
							for (i = 0; i < pixelCount; i++, p += 4)
								p.Set((byte)(stbi__get16be() >> 8));
						else
							for (i = 0; i < pixelCount; i++, p += 4)
								p.Set(stbi__get8());
					}
			}

			if (channelCount >= 4)
			{
				if (bits_per_channel == 16)
					throw new NotImplementedException();
				/*					for (i = (int)(0); (i) < (w * h); ++i)
									{
										ushort* pixel = (ushort*)(ptr) + 4 * i;
										if ((pixel[3] != 0) && (pixel[3] != 65535))
										{
											float a = (float)(pixel[3] / 65535.0f);
											float ra = (float)(1.0f / a);
											float inv_a = (float)(65535.0f * (1 - ra));
											pixel[0] = ((ushort)(pixel[0] * ra + inv_a));
											pixel[1] = ((ushort)(pixel[1] * ra + inv_a));
											pixel[2] = ((ushort)(pixel[2] * ra + inv_a));
										}
									}*/
				for (i = 0; i < w * h; ++i)
				{
					var pixel = ptr + 4 * i;
					if (pixel[3] != 0 && pixel[3] != 255)
					{
						var a = pixel[3] / 255.0f;
						var ra = 1.0f / a;
						var inv_a = 255.0f * (1 - ra);
						pixel[0] = (byte)(pixel[0] * ra + inv_a);
						pixel[1] = (byte)(pixel[1] * ra + inv_a);
						pixel[2] = (byte)(pixel[2] * ra + inv_a);
					}
				}
			}

			var req_comp = requiredComponents.ToReqComp();
			if (req_comp != 0 && req_comp != 4)
			{
				if (bits_per_channel == 16)
					_out_ = Conversion.stbi__convert_format16(_out_, 4, req_comp, (uint)w, (uint)h);
				else
					_out_ = Conversion.stbi__convert_format(_out_, 4, req_comp, (uint)w, (uint)h);
			}

			return new ImageResult
			{
				Width = w,
				Height = h,
				SourceComponents = ColorComponents.RedGreenBlueAlpha,
				ColorComponents = requiredComponents != null
					? requiredComponents.Value
					: ColorComponents.RedGreenBlueAlpha,
				BitsPerChannel = bits_per_channel,
				Data = _out_
			};
		}

		public static bool Test(Stream stream)
		{
			var r = stream.stbi__get32be() == 0x38425053;
			stream.Rewind();

			return r;
		}

		public static ImageInfo? Info(Stream stream)
		{
			try
			{
				if (stream.stbi__get32be() != 0x38425053) return null;

				if (stream.stbi__get16be() != 1) return null;

				stream.stbi__skip(6);
				var channelCount = stream.stbi__get16be();
				if (channelCount < 0 || channelCount > 16) return null;

				var height = (int)stream.stbi__get32be();
				var width = (int)stream.stbi__get32be();
				var depth = stream.stbi__get16be();
				if (depth != 8 && depth != 16) return null;

				if (stream.stbi__get16be() != 3) return null;

				return new ImageInfo
				{
					Width = width,
					Height = height,
					ColorComponents = ColorComponents.RedGreenBlueAlpha,
					BitsPerChannel = depth
				};
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null, int bpc = 8)
		{
			var decoder = new PsdDecoder(stream);
			return decoder.InternalDecode(requiredComponents, bpc);
		}
	}
}
using System.IO;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
#if !STBSHARP_INTERNAL
	public
#else
	internal
#endif
	class TgaDecoder : Decoder
	{
		private TgaDecoder(Stream stream) : base(stream)
		{
		}

		private static int stbi__tga_get_comp(int bits_per_pixel, int is_grey, out int is_rgb16)
		{
			is_rgb16 = 0;
			switch (bits_per_pixel)
			{
				case 8:
					return 1;
				case 15:
				case 16:
					if (bits_per_pixel == 16 && is_grey != 0)
						return 2;
					is_rgb16 = 1;
					return 3;
				case 24:
				case 32:
					return bits_per_pixel / 8;
				default:
					return 0;
			}
		}

		private void stbi__tga_read_rgb16(FakePtr<byte> _out_)
		{
			var px = (ushort)stbi__get16le();
			var fiveBitMask = (ushort)31;
			var r = (px >> 10) & fiveBitMask;
			var g = (px >> 5) & fiveBitMask;
			var b = px & fiveBitMask;
			_out_[0] = (byte)(r * 255 / 31);
			_out_[1] = (byte)(g * 255 / 31);
			_out_[2] = (byte)(b * 255 / 31);
		}

		private ImageResult InternalDecode(ColorComponents? requiredComponents)
		{
			var tga_offset = (int)stbi__get8();
			var tga_indexed = (int)stbi__get8();
			var tga_image_type = (int)stbi__get8();
			var tga_is_RLE = 0;
			var tga_palette_start = stbi__get16le();
			var tga_palette_len = stbi__get16le();
			var tga_palette_bits = (int)stbi__get8();
			var tga_x_origin = stbi__get16le();
			var tga_y_origin = stbi__get16le();
			var tga_width = stbi__get16le();
			var tga_height = stbi__get16le();
			var tga_bits_per_pixel = (int)stbi__get8();
			var tga_comp = 0;
			var tga_rgb16 = 0;
			var tga_inverted = (int)stbi__get8();
			byte[] tga_data;
			byte[] tga_palette = null;
			var i = 0;
			var j = 0;
			var raw_data = new byte[4];
			raw_data[0] = 0;

			var RLE_count = 0;
			var RLE_repeating = 0;
			var read_next_pixel = 1;
			if (tga_image_type >= 8)
			{
				tga_image_type -= 8;
				tga_is_RLE = 1;
			}

			tga_inverted = 1 - ((tga_inverted >> 5) & 1);
			if (tga_indexed != 0)
				tga_comp = stbi__tga_get_comp(tga_palette_bits, 0, out tga_rgb16);
			else
				tga_comp = stbi__tga_get_comp(tga_bits_per_pixel, tga_image_type == 3 ? 1 : 0, out tga_rgb16);
			if (tga_comp == 0)
				stbi__err(""bad format"");

			tga_data = new byte[tga_width * tga_height * tga_comp];
			stbi__skip(tga_offset);
			if (tga_indexed == 0 && tga_is_RLE == 0 && tga_rgb16 == 0)
			{
				for (i = 0; i < tga_height; ++i)
				{
					var row = tga_inverted != 0 ? tga_height - i - 1 : i;
					stbi__getn(tga_data, row * tga_width * tga_comp, tga_width * tga_comp);
				}
			}
			else
			{
				if (tga_indexed != 0)
				{
					stbi__skip(tga_palette_start);
					tga_palette = new byte[tga_palette_len * tga_comp];
					if (tga_rgb16 != 0)
					{
						var pal_entry = new FakePtr<byte>(tga_palette);
						for (i = 0; i < tga_palette_len; ++i)
						{
							stbi__tga_read_rgb16(pal_entry);
							pal_entry += tga_comp;
						}
					}
					else if (!stbi__getn(tga_palette, 0, tga_palette_len * tga_comp))
					{
						stbi__err(""bad palette"");
					}
				}

				for (i = 0; i < tga_width * tga_height; ++i)
				{
					if (tga_is_RLE != 0)
					{
						if (RLE_count == 0)
						{
							var RLE_cmd = (int)stbi__get8();
							RLE_count = 1 + (RLE_cmd & 127);
							RLE_repeating = RLE_cmd >> 7;
							read_next_pixel = 1;
						}
						else if (RLE_repeating == 0)
						{
							read_next_pixel = 1;
						}
					}
					else
					{
						read_next_pixel = 1;
					}

					if (read_next_pixel != 0)
					{
						if (tga_indexed != 0)
						{
							var pal_idx = tga_bits_per_pixel == 8 ? stbi__get8() : stbi__get16le();
							if (pal_idx >= tga_palette_len) pal_idx = 0;
							pal_idx *= tga_comp;
							for (j = 0; j < tga_comp; ++j) raw_data[j] = tga_palette[pal_idx + j];
						}
						else if (tga_rgb16 != 0)
						{
							stbi__tga_read_rgb16(new FakePtr<byte>(raw_data));
						}
						else
						{
							for (j = 0; j < tga_comp; ++j) raw_data[j] = stbi__get8();
						}

						read_next_pixel = 0;
					}

					for (j = 0; j < tga_comp; ++j) tga_data[i * tga_comp + j] = raw_data[j];
					--RLE_count;
				}

				if (tga_inverted != 0)
					for (j = 0; j * 2 < tga_height; ++j)
					{
						var index1 = j * tga_width * tga_comp;
						var index2 = (tga_height - 1 - j) * tga_width * tga_comp;
						for (i = tga_width * tga_comp; i > 0; --i)
						{
							var temp = tga_data[index1];
							tga_data[index1] = tga_data[index2];
							tga_data[index2] = temp;
							++index1;
							++index2;
						}
					}
			}

			if (tga_comp >= 3 && tga_rgb16 == 0)
			{
				var tga_pixel = new FakePtr<byte>(tga_data);
				for (i = 0; i < tga_width * tga_height; ++i)
				{
					var temp = tga_pixel[0];
					tga_pixel[0] = tga_pixel[2];
					tga_pixel[2] = temp;
					tga_pixel += tga_comp;
				}
			}

			var req_comp = requiredComponents.ToReqComp();
			if (req_comp != 0 && req_comp != tga_comp)
				tga_data = Conversion.stbi__convert_format(tga_data, tga_comp, req_comp, (uint)tga_width,
					(uint)tga_height);
			tga_palette_start = tga_palette_len = tga_palette_bits = tga_x_origin = tga_y_origin = 0;

			return new ImageResult
			{
				Width = tga_width,
				Height = tga_height,
				SourceComponents = (ColorComponents)tga_comp,
				ColorComponents = requiredComponents != null ? requiredComponents.Value : (ColorComponents)tga_comp,
				BitsPerChannel = 8,
				Data = tga_data
			};
		}

		public static bool Test(Stream stream)
		{
			try
			{
				stream.stbi__get8();
				var tga_color_type = (int)stream.stbi__get8();
				if (tga_color_type > 1)
					return false;
				var sz = (int)stream.stbi__get8();
				if (tga_color_type == 1)
				{
					if (sz != 1 && sz != 9)
						return false;
					stream.stbi__skip(4);
					sz = stream.stbi__get8();
					if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32)
						return false;
					stream.stbi__skip(4);
				}
				else
				{
					if (sz != 2 && sz != 3 && sz != 10 && sz != 11)
						return false;
					stream.stbi__skip(9);
				}

				if (stream.stbi__get16le() < 1)
					return false;
				if (stream.stbi__get16le() < 1)
					return false;
				sz = stream.stbi__get8();
				if (tga_color_type == 1 && sz != 8 && sz != 16)
					return false;
				if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32)
					return false;

				return true;
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageInfo? Info(Stream stream)
		{
			try
			{
				var tga_w = 0;
				var tga_h = 0;
				var tga_comp = 0;
				var tga_image_type = 0;
				var tga_bits_per_pixel = 0;
				var tga_colormap_bpp = 0;
				var sz = 0;
				var tga_colormap_type = 0;
				stream.stbi__get8();
				tga_colormap_type = stream.stbi__get8();
				if (tga_colormap_type > 1) return null;

				tga_image_type = stream.stbi__get8();
				if (tga_colormap_type == 1)
				{
					if (tga_image_type != 1 && tga_image_type != 9) return null;
					stream.stbi__skip(4);
					sz = stream.stbi__get8();
					if (sz != 8 && sz != 15 && sz != 16 && sz != 24 && sz != 32) return null;
					stream.stbi__skip(4);
					tga_colormap_bpp = sz;
				}
				else
				{
					if (tga_image_type != 2 && tga_image_type != 3 && tga_image_type != 10 && tga_image_type != 11)
						return null;
					stream.stbi__skip(9);
					tga_colormap_bpp = 0;
				}

				tga_w = stream.stbi__get16le();
				if (tga_w < 1) return null;

				tga_h = stream.stbi__get16le();
				if (tga_h < 1) return null;

				tga_bits_per_pixel = stream.stbi__get8();
				stream.stbi__get8();
				int is_rgb16;
				if (tga_colormap_bpp != 0)
				{
					if (tga_bits_per_pixel != 8 && tga_bits_per_pixel != 16) return null;
					tga_comp = stbi__tga_get_comp(tga_colormap_bpp, 0, out is_rgb16);
				}
				else
				{
					tga_comp = stbi__tga_get_comp(tga_bits_per_pixel,
						tga_image_type == 3 || tga_image_type == 11 ? 1 : 0, out is_rgb16);
				}

				if (tga_comp == 0) return null;

				return new ImageInfo
				{
					Width = tga_w,
					Height = tga_h,
					ColorComponents = (ColorComponents)tga_comp,
					BitsPerChannel = tga_bits_per_pixel
				};
			}
			finally
			{
				stream.Rewind();
			}
		}

		public static ImageResult Decode(Stream stream, ColorComponents? requiredComponents = null)
		{
			var decoder = new TgaDecoder(stream);
			return decoder.InternalDecode(requiredComponents);
		}
	}
}
using System;
using StbImageSharp.Utility;

namespace StbImageSharp.Decoding
{
	internal class ZLib
	{
		private class stbi__zhuffman
		{
			public readonly ushort[] fast = new ushort[1 << 9];
			public readonly ushort[] firstcode = new ushort[16];
			public readonly ushort[] firstsymbol = new ushort[16];
			public readonly int[] maxcode = new int[17];
			public readonly byte[] size = new byte[288];
			public readonly ushort[] value = new ushort[288];
		}

		private static readonly int[] stbi__zlength_base =
		{
			3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195,
			227, 258, 0, 0
		};

		private static readonly int[] stbi__zlength_extra =
			{0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0, 0, 0};

		private static readonly int[] stbi__zdist_base =
		{
			1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097,
			6145, 8193, 12289, 16385, 24577, 0, 0
		};

		private static readonly int[] stbi__zdist_extra =
			{0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13};

		private static readonly byte[] stbi__zdefault_length =
		{
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
			9, 9, 9, 9, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8, 8
		};

		private static readonly byte[] stbi__zdefault_distance =
			{5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5};

		private static readonly byte[] length_dezigzag =
			{16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15};

		private uint code_buffer;
		private int num_bits;
		private readonly stbi__zhuffman z_distance = new stbi__zhuffman();
		private int z_expandable;
		private readonly stbi__zhuffman z_length = new stbi__zhuffman();

		private FakePtr<byte> zbuffer;
		private FakePtr<byte> zbuffer_end;
		private FakePtr<byte> zout;
		private FakePtr<byte> zout_end;
		private byte[] zout_start;

		private byte stbi__zget8()
		{
			if (zbuffer.Offset >= zbuffer_end.Offset)
				return 0;
			return zbuffer.GetAndIncrease();
		}

		private void stbi__fill_bits()
		{
			do
			{
				code_buffer |= (uint)stbi__zget8() << num_bits;
				num_bits += 8;
			} while (num_bits <= 24);
		}

		private uint stbi__zreceive(int n)
		{
			uint k = 0;
			if (num_bits < n)
				stbi__fill_bits();
			k = (uint)(code_buffer & ((1 << n) - 1));
			code_buffer >>= n;
			num_bits -= n;
			return k;
		}

		private int stbi__zhuffman_decode_slowpath(stbi__zhuffman z)
		{
			var b = 0;
			var s = 0;
			var k = 0;
			k = MathExtensions.stbi__bit_reverse((int)code_buffer, 16);
			for (s = 9 + 1; ; ++s)
				if (k < z.maxcode[s])
					break;
			if (s == 16)
				return -1;
			b = (k >> (16 - s)) - z.firstcode[s] + z.firstsymbol[s];
			code_buffer >>= s;
			num_bits -= s;
			return z.value[b];
		}

		private int stbi__zhuffman_decode(stbi__zhuffman z)
		{
			var b = 0;
			var s = 0;
			if (num_bits < 16)
				stbi__fill_bits();
			b = z.fast[code_buffer & ((1 << 9) - 1)];
			if (b != 0)
			{
				s = b >> 9;
				code_buffer >>= s;
				num_bits -= s;
				return b & 511;
			}

			return stbi__zhuffman_decode_slowpath(z);
		}

		private int stbi__zexpand(FakePtr<byte> zout, int n)
		{
			var cur = 0;
			var limit = 0;
			var old_limit = 0;
			this.zout = zout;
			if (z_expandable == 0)
				Decoder.stbi__err(""output buffer limit"");
			cur = this.zout.Offset;
			limit = old_limit = zout_end.Offset;
			while (cur + n > limit) limit *= 2;

			Array.Resize(ref zout_start, limit);
			this.zout = new FakePtr<byte>(zout_start, cur);
			zout_end = new FakePtr<byte>(zout_start, limit);
			return 1;
		}

		private int stbi__parse_huffman_block()
		{
			var zout = this.zout;
			for (; ; )
			{
				var z = stbi__zhuffman_decode(z_length);
				if (z < 256)
				{
					if (z < 0)
						Decoder.stbi__err(""bad huffman code"");
					if (zout.Offset >= zout_end.Offset)
					{
						if (stbi__zexpand(zout, 1) == 0)
							return 0;
						zout = this.zout;
					}

					zout.SetAndIncrease((byte)z);
				}
				else
				{
					var len = 0;
					var dist = 0;
					if (z == 256)
					{
						this.zout = zout;
						return 1;
					}

					z -= 257;
					len = stbi__zlength_base[z];
					if (stbi__zlength_extra[z] != 0)
						len += (int)stbi__zreceive(stbi__zlength_extra[z]);
					z = stbi__zhuffman_decode(z_distance);
					if (z < 0)
						Decoder.stbi__err(""bad huffman code"");
					dist = stbi__zdist_base[z];
					if (stbi__zdist_extra[z] != 0)
						dist += (int)stbi__zreceive(stbi__zdist_extra[z]);
					if (zout.Offset < dist)
						Decoder.stbi__err(""bad dist"");
					if (zout.Offset + len > zout_end.Offset)
					{
						if (stbi__zexpand(zout, len) == 0)
							return 0;
						zout = this.zout;
					}

					var p = new FakePtr<byte>(zout, -dist);
					if (dist == 1)
					{
						var v = p.Value;
						if (len > 0)
						{
							zout.memset(v, len);
							zout += len;
						}
					}
					else
					{
						if (len != 0)
							do
							{
								zout.SetAndIncrease(p.GetAndIncrease());
							} while (--len != 0);
					}
				}
			}
		}

		private static int stbi__zbuild_huffman(stbi__zhuffman z, FakePtr<byte> sizelist, int num)
		{
			var i = 0;
			var k = 0;
			var code = 0;
			var next_code = new int[16];
			var sizes = new int[17];
			sizes.Clear();
			z.fast.Clear();
			for (i = 0; i < num; ++i) ++sizes[sizelist[i]];
			sizes[0] = 0;
			for (i = 1; i < 16; ++i)
				if (sizes[i] > 1 << i)
					Decoder.stbi__err(""bad sizes"");
			code = 0;
			for (i = 1; i < 16; ++i)
			{
				next_code[i] = code;
				z.firstcode[i] = (ushort)code;
				z.firstsymbol[i] = (ushort)k;
				code = code + sizes[i];
				if (sizes[i] != 0)
					if (code - 1 >= 1 << i)
						Decoder.stbi__err(""bad codelengths"");
				z.maxcode[i] = code << (16 - i);
				code <<= 1;
				k += sizes[i];
			}

			z.maxcode[16] = 0x10000;
			for (i = 0; i < num; ++i)
			{
				var s = (int)sizelist[i];
				if (s != 0)
				{
					var c = next_code[s] - z.firstcode[s] + z.firstsymbol[s];
					var fastv = (ushort)((s << 9) | i);
					z.size[c] = (byte)s;
					z.value[c] = (ushort)i;
					if (s <= 9)
					{
						var j = MathExtensions.stbi__bit_reverse(next_code[s], s);
						while (j < 1 << 9)
						{
							z.fast[j] = fastv;
							j += 1 << s;
						}
					}

					++next_code[s];
				}
			}

			return 1;
		}

		private int stbi__compute_huffman_codes()
		{
			var z_codelength = new stbi__zhuffman();
			var lencodes = new byte[286 + 32 + 137];
			var codelength_sizes = new byte[19];
			var i = 0;
			var n = 0;
			var hlit = (int)(stbi__zreceive(5) + 257);
			var hdist = (int)(stbi__zreceive(5) + 1);
			var hclen = (int)(stbi__zreceive(4) + 4);
			var ntot = hlit + hdist;
			codelength_sizes.Clear();
			for (i = 0; i < hclen; ++i)
			{
				var s = (int)stbi__zreceive(3);
				codelength_sizes[length_dezigzag[i]] = (byte)s;
			}

			if (stbi__zbuild_huffman(z_codelength, new FakePtr<byte>(codelength_sizes), 19) == 0)
				return 0;
			n = 0;
			while (n < ntot)
			{
				var c = stbi__zhuffman_decode(z_codelength);
				if (c < 0 || c >= 19)
					Decoder.stbi__err(""bad codelengths"");
				if (c < 16)
				{
					lencodes[n++] = (byte)c;
				}
				else
				{
					var fill = (byte)0;
					if (c == 16)
					{
						c = (int)(stbi__zreceive(2) + 3);
						if (n == 0)
							Decoder.stbi__err(""bad codelengths"");
						fill = lencodes[n - 1];
					}
					else if (c == 17)
					{
						c = (int)(stbi__zreceive(3) + 3);
					}
					else
					{
						c = (int)(stbi__zreceive(7) + 11);
					}

					if (ntot - n < c)
						Decoder.stbi__err(""bad codelengths"");
					lencodes.Set(n, c, fill);
					n += c;
				}
			}

			if (n != ntot)
				Decoder.stbi__err(""bad codelengths"");
			if (stbi__zbuild_huffman(z_length, new FakePtr<byte>(lencodes), hlit) == 0)
				return 0;
			if (stbi__zbuild_huffman(z_distance, new FakePtr<byte>(lencodes, hlit), hdist) == 0)
				return 0;
			return 1;
		}

		private int stbi__parse_uncompressed_block()
		{
			var header = new byte[4];
			var len = 0;
			var nlen = 0;
			var k = 0;
			if ((num_bits & 7) != 0)
				stbi__zreceive(num_bits & 7);
			k = 0;
			while (num_bits > 0)
			{
				header[k++] = (byte)(code_buffer & 255);
				code_buffer >>= 8;
				num_bits -= 8;
			}

			while (k < 4) header[k++] = stbi__zget8();
			len = header[1] * 256 + header[0];
			nlen = header[3] * 256 + header[2];
			if (nlen != (len ^ 0xffff))
				Decoder.stbi__err(""zlib corrupt"");
			if (zbuffer.Offset + len > zbuffer_end.Offset)
				Decoder.stbi__err(""read past buffer"");
			if (zout.Offset + len > zout_end.Offset)
				if (stbi__zexpand(zout, len) == 0)
					return 0;
			for (var i = 0; i < len; i++) zout[i] = zbuffer[i];
			zbuffer += len;
			zout += len;
			return 1;
		}

		private int stbi__parse_zlib_header()
		{
			var cmf = (int)stbi__zget8();
			var cm = cmf & 15;
			var flg = (int)stbi__zget8();
			if ((cmf * 256 + flg) % 31 != 0)
				Decoder.stbi__err(""bad zlib header"");
			if ((flg & 32) != 0)
				Decoder.stbi__err(""no preset dict"");
			if (cm != 8)
				Decoder.stbi__err(""bad compression"");
			return 1;
		}

		private int stbi__parse_zlib(int parse_header)
		{
			var final = 0;
			var type = 0;
			if (parse_header != 0)
				if (stbi__parse_zlib_header() == 0)
					return 0;
			num_bits = 0;
			code_buffer = 0;
			do
			{
				final = (int)stbi__zreceive(1);
				type = (int)stbi__zreceive(2);
				if (type == 0)
				{
					if (stbi__parse_uncompressed_block() == 0)
						return 0;
				}
				else if (type == 3)
				{
					return 0;
				}
				else
				{
					if (type == 1)
					{
						if (stbi__zbuild_huffman(z_length, new FakePtr<byte>(stbi__zdefault_length), 288) == 0)
							return 0;
						if (stbi__zbuild_huffman(z_distance, new FakePtr<byte>(stbi__zdefault_distance), 32) == 0)
							return 0;
					}
					else
					{
						if (stbi__compute_huffman_codes() == 0)
							return 0;
					}

					if (stbi__parse_huffman_block() == 0)
						return 0;
				}
			} while (final == 0);

			return 1;
		}

		private int stbi__do_zlib(byte[] obuf, int olen, int exp, int parse_header)
		{
			zout_start = obuf;
			zout = new FakePtr<byte>(obuf);
			zout_end = new FakePtr<byte>(obuf, olen);
			z_expandable = exp;
			return stbi__parse_zlib(parse_header);
		}

		public static byte[] stbi_zlib_decode_malloc_guesssize_headerflag(byte[] buffer, int len, int initial_size,
			out int outlen, int parse_header)
		{
			outlen = 0;
			var a = new ZLib();
			var p = new byte[initial_size];
			a.zbuffer = new FakePtr<byte>(buffer);
			a.zbuffer_end = new FakePtr<byte>(buffer, +len);
			if (a.stbi__do_zlib(p, initial_size, 1, parse_header) != 0)
			{
				outlen = a.zout.Offset;
				return a.zout_start;
			}

			return null;
		}
	}
}
// a 128x128 JPEG (quality 85, 4:2:0) and a 128x128 RGBA PNG (made with Pillow), each decoded n times by SafeStbImageSharp
var jpg = System.Convert.FromBase64String(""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"");
var png = System.Convert.FromBase64String(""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"");
long sum = 0;
for (int r = 0; r < n; r++)
{
    var a = StbImageSharp.ImageResult.FromMemory(jpg, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
    var b = StbImageSharp.ImageResult.FromMemory(png, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
    for (int i = 0; i < a.Data.Length; i += 7) sum += a.Data[i];
    for (int i = 0; i < b.Data.Length; i += 7) sum += b.Data[i];
    sum += a.Width * 1000 + b.Height;
}
return sum;
";

        public static long Native(int n)
        {
            // a 128x128 JPEG (quality 85, 4:2:0) and a 128x128 RGBA PNG (made with Pillow), each decoded n times by SafeStbImageSharp
            var jpg = System.Convert.FromBase64String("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");
            var png = System.Convert.FromBase64String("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");
            long sum = 0;
            for (int r = 0; r < n; r++)
            {
                var a = StbImageSharp.ImageResult.FromMemory(jpg, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                var b = StbImageSharp.ImageResult.FromMemory(png, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                for (int i = 0; i < a.Data.Length; i += 7) sum += a.Data[i];
                for (int i = 0; i < b.Data.Length; i += 7) sum += b.Data[i];
                sum += a.Width * 1000 + b.Height;
            }
            return sum;
        }
    }
}
