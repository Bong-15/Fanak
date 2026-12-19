using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class RegisteredSignature
    {
        public readonly string Name;
        public readonly string FilePath;

        public RegisteredSignature(string name, string filePath)
        {
            Name = name;
            FilePath = filePath;
        }

        public override string ToString() { return Name; }
    }

    // Keep user signatures in the current Windows account, outside the portable app distribution.
    internal sealed class SignatureLibrary
    {
        internal static readonly SignatureLibrary Default = new SignatureLibrary(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fanak", "Signatures"));

        private readonly string _directory;
        public event Action Changed;

        internal SignatureLibrary(string directory)
        {
            _directory = Path.GetFullPath(directory);
        }

        public RegisteredSignature[] List()
        {
            if (!Directory.Exists(_directory)) return new RegisteredSignature[0];
            return Directory.GetFiles(_directory, "*.png", SearchOption.TopDirectoryOnly)
                .Where(path => string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                .Select(path => new RegisteredSignature(Path.GetFileNameWithoutExtension(path), path))
                .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        public RegisteredSignature Register(string name, BitmapSource image)
        {
            if (image == null) throw new ArgumentException("등록할 서명 이미지를 선택해 주세요.");
            string destination = PathFor(name);
            Directory.CreateDirectory(_directory);
            CheckAvailable(destination);
            string temporary = Path.Combine(_directory, ".fanak-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Converter.WriteImage(image, temporary, "PNG");
                File.Move(temporary, destination);
            }
            finally { Converter.TryDelete(temporary); }
            OnChanged();
            return Entry(destination);
        }

        public RegisteredSignature Rename(string originalName, string newName)
        {
            string original = PathFor(originalName), destination = PathFor(newName);
            if (!File.Exists(original)) throw new FileNotFoundException("등록된 서명을 찾을 수 없습니다.");
            if (string.Equals(original, destination, StringComparison.OrdinalIgnoreCase)) return Entry(original);
            CheckAvailable(destination);
            File.Move(original, destination);
            OnChanged();
            return Entry(destination);
        }

        public void Remove(string name)
        {
            File.Delete(PathFor(name));
            OnChanged();
        }

        private string PathFor(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 80 || name.EndsWith(".") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("서명 이름은 1~80자로 입력하고 파일명에 사용할 수 없는 문자는 빼 주세요.");
            string firstPart = name.Split('.')[0].ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }.Contains(firstPart) ||
                (firstPart.Length == 4 && (firstPart.StartsWith("COM") || firstPart.StartsWith("LPT")) && firstPart[3] >= '0' && firstPart[3] <= '9'))
                throw new ArgumentException("다른 서명 이름을 입력해 주세요.");
            return Path.Combine(_directory, name + ".png");
        }

        private static RegisteredSignature Entry(string file) { return new RegisteredSignature(Path.GetFileNameWithoutExtension(file), file); }
        private static void CheckAvailable(string path) { if (File.Exists(path)) throw new IOException("이미 같은 이름의 서명이 등록되어 있습니다."); }
        private void OnChanged() { var handler = Changed; if (handler != null) handler(); }
    }
}
