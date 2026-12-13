using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Civis.Metropolis.CoreAdapter
{
    internal sealed class JsonParseException : FormatException
    {
        public JsonParseException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Strict, zero-dependency RFC 8259 JSON parser compatible with netstandard2.1 (Unity Mono)
    /// and net8.0 without bundling Newtonsoft.Json or System.Text.Json.
    /// Rejects trailing tokens, duplicate object keys, NaN/Infinity, and malformed escapes.
    /// </summary>
    internal sealed class MiniJsonParser
    {
        private readonly string _text;
        private int _pos;

        private MiniJsonParser(string text)
        {
            _text = text;
            _pos = 0;
        }

        public static object Parse(string json)
        {
            if (json == null)
            {
                throw new JsonParseException("JSON input is null.");
            }

            var parser = new MiniJsonParser(json);
            parser.SkipWhitespace();
            if (parser._pos >= parser._text.Length)
            {
                throw new JsonParseException("JSON input is empty.");
            }

            object value = parser.ParseValue(0);
            parser.SkipWhitespace();
            if (parser._pos != parser._text.Length)
            {
                throw new JsonParseException("Unexpected trailing content at position " + parser._pos + ".");
            }

            return value;
        }

        private object ParseValue(int depth)
        {
            if (depth > 64)
            {
                throw new JsonParseException("JSON nesting depth exceeded.");
            }

            SkipWhitespace();
            if (_pos >= _text.Length)
            {
                throw new JsonParseException("Unexpected end of JSON input.");
            }

            char ch = _text[_pos];
            switch (ch)
            {
                case '{':
                    return ParseObject(depth + 1);
                case '[':
                    return ParseArray(depth + 1);
                case '"':
                    return ParseString();
                case 't':
                    ConsumeLiteral("true");
                    return true;
                case 'f':
                    ConsumeLiteral("false");
                    return false;
                case 'n':
                    ConsumeLiteral("null");
                    return null;
                default:
                    if (ch == '-' || (ch >= '0' && ch <= '9'))
                    {
                        return ParseNumber();
                    }

                    throw new JsonParseException("Unexpected character '" + ch + "' at position " + _pos + ".");
            }
        }

        private Dictionary<string, object> ParseObject(int depth)
        {
            Expect('{');
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            SkipWhitespace();
            if (Peek('}'))
            {
                _pos++;
                return dict;
            }

            while (true)
            {
                SkipWhitespace();
                if (!Peek('"'))
                {
                    throw new JsonParseException("Expected object property name string at position " + _pos + ".");
                }

                string key = ParseString();
                if (dict.ContainsKey(key))
                {
                    throw new JsonParseException("Duplicate JSON object key '" + key + "'.");
                }

                SkipWhitespace();
                Expect(':');
                object value = ParseValue(depth);
                dict[key] = value;

                SkipWhitespace();
                if (Peek('}'))
                {
                    _pos++;
                    return dict;
                }

                Expect(',');
            }
        }

        private List<object> ParseArray(int depth)
        {
            Expect('[');
            var list = new List<object>();
            SkipWhitespace();
            if (Peek(']'))
            {
                _pos++;
                return list;
            }

            while (true)
            {
                list.Add(ParseValue(depth));
                SkipWhitespace();
                if (Peek(']'))
                {
                    _pos++;
                    return list;
                }

                Expect(',');
            }
        }

        private string ParseString()
        {
            Expect('"');
            var sb = new StringBuilder();
            while (_pos < _text.Length)
            {
                char ch = _text[_pos++];
                if (ch == '"')
                {
                    return sb.ToString();
                }

                if (ch < 0x20)
                {
                    throw new JsonParseException("Unescaped control character in string at position " + (_pos - 1) + ".");
                }

                if (ch != '\\')
                {
                    sb.Append(ch);
                    continue;
                }

                if (_pos >= _text.Length)
                {
                    throw new JsonParseException("Unterminated escape sequence in string.");
                }

                char esc = _text[_pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_pos + 4 > _text.Length)
                        {
                            throw new JsonParseException("Incomplete unicode escape sequence.");
                        }

                        string hex = _text.Substring(_pos, 4);
                        if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                        {
                            throw new JsonParseException("Invalid unicode escape '\\u" + hex + "'.");
                        }

                        sb.Append((char)code);
                        _pos += 4;
                        break;
                    default:
                        throw new JsonParseException("Invalid escape character '\\" + esc + "'.");
                }
            }

            throw new JsonParseException("Unterminated JSON string.");
        }

        private object ParseNumber()
        {
            int start = _pos;
            bool isFloat = false;

            if (Peek('-'))
            {
                _pos++;
            }

            if (_pos >= _text.Length)
            {
                throw new JsonParseException("Invalid number at position " + start + ".");
            }

            if (_text[_pos] == '0')
            {
                _pos++;
            }
            else if (_text[_pos] >= '1' && _text[_pos] <= '9')
            {
                while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9')
                {
                    _pos++;
                }
            }
            else
            {
                throw new JsonParseException("Invalid number digit at position " + _pos + ".");
            }

            if (_pos < _text.Length && _text[_pos] == '.')
            {
                isFloat = true;
                _pos++;
                int fracStart = _pos;
                while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9')
                {
                    _pos++;
                }

                if (_pos == fracStart)
                {
                    throw new JsonParseException("Expected fraction digit at position " + _pos + ".");
                }
            }

            if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                isFloat = true;
                _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-'))
                {
                    _pos++;
                }

                int expStart = _pos;
                while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9')
                {
                    _pos++;
                }

                if (_pos == expStart)
                {
                    throw new JsonParseException("Expected exponent digit at position " + _pos + ".");
                }
            }

            string token = _text.Substring(start, _pos - start);
            if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long i64))
            {
                return i64;
            }

            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                && !double.IsNaN(d)
                && !double.IsInfinity(d))
            {
                return d;
            }

            throw new JsonParseException("Numeric value out of range: '" + token + "'.");
        }

        private void ConsumeLiteral(string literal)
        {
            if (_pos + literal.Length > _text.Length
                || string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
            {
                throw new JsonParseException("Expected '" + literal + "' at position " + _pos + ".");
            }

            _pos += literal.Length;
        }

        private void Expect(char expected)
        {
            if (_pos >= _text.Length || _text[_pos] != expected)
            {
                throw new JsonParseException("Expected '" + expected + "' at position " + _pos + ".");
            }

            _pos++;
        }

        private bool Peek(char expected)
        {
            return _pos < _text.Length && _text[_pos] == expected;
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length)
            {
                char ch = _text[_pos];
                if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }
        }
    }
}
