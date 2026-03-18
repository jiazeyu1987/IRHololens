using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MRRegisterBridge
{
    // Lightweight JSON parser/serializer adapted for Unity runtime usage.
    public static class MRMiniJson
    {
        public static object Deserialize(string json)
        {
            if (json == null)
            {
                return null;
            }

            return Parser.Parse(json);
        }

        public static string Serialize(object obj)
        {
            return Serializer.Serialize(obj);
        }

        private sealed class Parser : IDisposable
        {
            private const string WordBreak = "{}[],:\"";
            private readonly string _json;
            private int _index;

            private Parser(string json)
            {
                _json = json;
                _index = 0;
            }

            public static object Parse(string json)
            {
                using (var parser = new Parser(json))
                {
                    return parser.ParseValue();
                }
            }

            public void Dispose()
            {
            }

            private Dictionary<string, object> ParseObject()
            {
                var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                _index++; // {
                while (true)
                {
                    var token = NextToken;
                    if (token == Token.None)
                    {
                        return null;
                    }
                    if (token == Token.CurlyClose)
                    {
                        _index++;
                        return dict;
                    }

                    var name = ParseString();
                    if (name == null)
                    {
                        return null;
                    }

                    token = NextToken;
                    if (token != Token.Colon)
                    {
                        return null;
                    }
                    _index++; // :

                    dict[name] = ParseValue();

                    token = NextToken;
                    if (token == Token.Comma)
                    {
                        _index++;
                        continue;
                    }
                    if (token == Token.CurlyClose)
                    {
                        _index++;
                        return dict;
                    }
                }
            }

            private List<object> ParseArray()
            {
                var list = new List<object>();
                _index++; // [
                while (true)
                {
                    var token = NextToken;
                    if (token == Token.None)
                    {
                        return null;
                    }
                    if (token == Token.SquaredClose)
                    {
                        _index++;
                        return list;
                    }

                    var value = ParseValue();
                    list.Add(value);

                    token = NextToken;
                    if (token == Token.Comma)
                    {
                        _index++;
                        continue;
                    }
                    if (token == Token.SquaredClose)
                    {
                        _index++;
                        return list;
                    }
                }
            }

            private object ParseValue()
            {
                var token = NextToken;
                switch (token)
                {
                    case Token.String:
                        return ParseString();
                    case Token.Number:
                        return ParseNumber();
                    case Token.CurlyOpen:
                        return ParseObject();
                    case Token.SquaredOpen:
                        return ParseArray();
                    case Token.True:
                        return true;
                    case Token.False:
                        return false;
                    case Token.Null:
                        return null;
                    default:
                        return null;
                }
            }

            private string ParseString()
            {
                var sb = new StringBuilder();
                _index++; // "
                while (_index < _json.Length)
                {
                    char c = _json[_index++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c == '\\')
                    {
                        if (_index >= _json.Length)
                        {
                            break;
                        }
                        c = _json[_index++];
                        switch (c)
                        {
                            case '"':
                            case '\\':
                            case '/':
                                sb.Append(c);
                                break;
                            case 'b':
                                sb.Append('\b');
                                break;
                            case 'f':
                                sb.Append('\f');
                                break;
                            case 'n':
                                sb.Append('\n');
                                break;
                            case 'r':
                                sb.Append('\r');
                                break;
                            case 't':
                                sb.Append('\t');
                                break;
                            case 'u':
                                if (_index + 4 <= _json.Length)
                                {
                                    var hex = _json.Substring(_index, 4);
                                    if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp))
                                    {
                                        sb.Append((char)cp);
                                    }
                                    _index += 4;
                                }
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return null;
            }

            private object ParseNumber()
            {
                int lastIndex = GetLastIndexOfNumber(_index);
                string num = _json.Substring(_index, lastIndex - _index + 1);
                _index = lastIndex + 1;
                if (num.IndexOf('.') != -1 || num.IndexOf('e') != -1 || num.IndexOf('E') != -1)
                {
                    if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    {
                        return d;
                    }
                    return 0.0;
                }
                if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                {
                    return l;
                }
                return 0L;
            }

            private int GetLastIndexOfNumber(int idx)
            {
                while (idx < _json.Length)
                {
                    char c = _json[idx];
                    if ("0123456789+-.eE".IndexOf(c) == -1)
                    {
                        break;
                    }
                    idx++;
                }
                return idx - 1;
            }

            private void EatWhitespace()
            {
                while (_index < _json.Length)
                {
                    if (!char.IsWhiteSpace(_json[_index]))
                    {
                        break;
                    }
                    _index++;
                }
            }

            private char PeekChar
            {
                get
                {
                    if (_index >= _json.Length)
                    {
                        return '\0';
                    }
                    return _json[_index];
                }
            }

            private string NextWord
            {
                get
                {
                    int start = _index;
                    while (_index < _json.Length && !char.IsWhiteSpace(_json[_index]) && WordBreak.IndexOf(_json[_index]) == -1)
                    {
                        _index++;
                    }
                    return _json.Substring(start, _index - start);
                }
            }

            private Token NextToken
            {
                get
                {
                    EatWhitespace();
                    if (_index >= _json.Length)
                    {
                        return Token.None;
                    }

                    char c = PeekChar;
                    switch (c)
                    {
                        case '{':
                            return Token.CurlyOpen;
                        case '}':
                            return Token.CurlyClose;
                        case '[':
                            return Token.SquaredOpen;
                        case ']':
                            return Token.SquaredClose;
                        case ',':
                            return Token.Comma;
                        case '"':
                            return Token.String;
                        case ':':
                            return Token.Colon;
                        case '-':
                        case '0':
                        case '1':
                        case '2':
                        case '3':
                        case '4':
                        case '5':
                        case '6':
                        case '7':
                        case '8':
                        case '9':
                            return Token.Number;
                    }

                    string word = NextWord;
                    switch (word)
                    {
                        case "false":
                            return Token.False;
                        case "true":
                            return Token.True;
                        case "null":
                            return Token.Null;
                    }
                    return Token.None;
                }
            }

            private enum Token
            {
                None,
                CurlyOpen,
                CurlyClose,
                SquaredOpen,
                SquaredClose,
                Colon,
                Comma,
                String,
                Number,
                True,
                False,
                Null
            }
        }

        private sealed class Serializer
        {
            private readonly StringBuilder _builder = new StringBuilder();

            public static string Serialize(object obj)
            {
                var serializer = new Serializer();
                serializer.SerializeValue(obj);
                return serializer._builder.ToString();
            }

            private void SerializeValue(object value)
            {
                if (value == null)
                {
                    _builder.Append("null");
                    return;
                }
                if (value is string str)
                {
                    SerializeString(str);
                    return;
                }
                if (value is bool b)
                {
                    _builder.Append(b ? "true" : "false");
                    return;
                }
                if (value is IDictionary dict)
                {
                    SerializeObject(dict);
                    return;
                }
                if (value is IList list)
                {
                    SerializeArray(list);
                    return;
                }
                if (value is char ch)
                {
                    SerializeString(ch.ToString());
                    return;
                }
                if (IsNumeric(value))
                {
                    SerializeNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                    return;
                }
                SerializeString(value.ToString());
            }

            private void SerializeObject(IDictionary obj)
            {
                bool first = true;
                _builder.Append('{');
                foreach (DictionaryEntry e in obj)
                {
                    if (!first)
                    {
                        _builder.Append(',');
                    }
                    SerializeString(e.Key.ToString());
                    _builder.Append(':');
                    SerializeValue(e.Value);
                    first = false;
                }
                _builder.Append('}');
            }

            private void SerializeArray(IList anArray)
            {
                _builder.Append('[');
                bool first = true;
                foreach (object obj in anArray)
                {
                    if (!first)
                    {
                        _builder.Append(',');
                    }
                    SerializeValue(obj);
                    first = false;
                }
                _builder.Append(']');
            }

            private void SerializeString(string str)
            {
                _builder.Append('"');
                foreach (char c in str)
                {
                    switch (c)
                    {
                        case '"':
                            _builder.Append("\\\"");
                            break;
                        case '\\':
                            _builder.Append("\\\\");
                            break;
                        case '\b':
                            _builder.Append("\\b");
                            break;
                        case '\f':
                            _builder.Append("\\f");
                            break;
                        case '\n':
                            _builder.Append("\\n");
                            break;
                        case '\r':
                            _builder.Append("\\r");
                            break;
                        case '\t':
                            _builder.Append("\\t");
                            break;
                        default:
                            if (c < 32 || c > 126)
                            {
                                _builder.Append("\\u");
                                _builder.Append(((int)c).ToString("x4"));
                            }
                            else
                            {
                                _builder.Append(c);
                            }
                            break;
                    }
                }
                _builder.Append('"');
            }

            private void SerializeNumber(double number)
            {
                _builder.Append(number.ToString("R", CultureInfo.InvariantCulture));
            }

            private bool IsNumeric(object value)
            {
                return value is sbyte || value is byte ||
                       value is short || value is ushort ||
                       value is int || value is uint ||
                       value is long || value is ulong ||
                       value is float || value is double || value is decimal;
            }
        }
    }
}
