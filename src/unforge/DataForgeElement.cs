using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Xml;

namespace unforge
{
	/// <summary>
	/// A lightweight XML element used while reading DataForge records. It replaces System.Xml's DOM,
	/// which allocates several objects per element and attribute (name table entries, attribute
	/// collections, text nodes) and takes a lock when creating attribute collections. Records are
	/// built as these elements and then written straight to an <see cref="XmlWriter"/>.
	/// </summary>
	public sealed class DataForgeElement
	{
		private List<KeyValuePair<String, String>> _attributes;
		private List<DataForgeElement> _children;

		public String Name { get; }

		public DataForgeElement(String name)
		{
			CheckName(name, ElementNameErrors, isAttribute: false);
			this.Name = name;
		}

		#region Name validation

		// System.Xml's DOM rejects names it cannot write, and DataForge has records whose names it
		// rejects (e.g. "ResourceType.Genmod Seeds"). Checks are cached per distinct name; the
		// value is the DOM's error message, or empty for a valid name.
		private static readonly ConcurrentDictionary<String, String> ElementNameErrors = new();
		private static readonly ConcurrentDictionary<String, String> AttributeNameErrors = new();
		private static readonly XmlDocument NameChecker = new();

		private static void CheckName(String name, ConcurrentDictionary<String, String> cache, Boolean isAttribute)
		{
			var error = cache.GetOrAdd(name, n =>
			{
				lock (NameChecker)
				{
					try
					{
						if (isAttribute) NameChecker.CreateAttribute(n);
						else NameChecker.CreateElement(n);

						return String.Empty;
					}
					catch (Exception ex)
					{
						return ex.Message;
					}
				}
			});

			if (error.Length > 0) throw new XmlException(error);
		}

		#endregion

		public Boolean HasAttributes => this._attributes != null && this._attributes.Count > 0;
		public Boolean HasChildren => this._children != null && this._children.Count > 0;

		/// <summary>
		/// No attributes and no children: such elements are left out of the output
		/// </summary>
		public Boolean IsEmpty => !this.HasAttributes && !this.HasChildren;

		public IReadOnlyList<KeyValuePair<String, String>> Attributes => (IReadOnlyList<KeyValuePair<String, String>>)this._attributes ?? Array.Empty<KeyValuePair<String, String>>();
		public IReadOnlyList<DataForgeElement> Children => (IReadOnlyList<DataForgeElement>)this._children ?? Array.Empty<DataForgeElement>();

		/// <summary>
		/// Adds an attribute. As with XmlAttributeCollection.Append, an existing attribute of the same
		/// name is removed and the new one goes at the end.
		/// </summary>
		public void AppendAttribute(String name, String value)
		{
			CheckName(name, AttributeNameErrors, isAttribute: true);

			var attributes = this._attributes ??= new List<KeyValuePair<String, String>>(4);

			for (var i = 0; i < attributes.Count; i++)
			{
				if (attributes[i].Key == name)
				{
					attributes.RemoveAt(i);
					break;
				}
			}

			attributes.Add(new KeyValuePair<String, String>(name, value));
		}

		public void AppendChild(DataForgeElement child) => (this._children ??= new List<DataForgeElement>(4)).Add(child);

		/// <summary>
		/// Writes the element as XmlElement.WriteTo would: attributes first, then children, and a
		/// self-closing tag when there are no children.
		/// </summary>
		public void WriteTo(XmlWriter writer)
		{
			writer.WriteStartElement(this.Name);

			if (this._attributes != null)
			{
				foreach (var attribute in this._attributes) writer.WriteAttributeString(attribute.Key, attribute.Value);
			}

			if (this._children != null)
			{
				foreach (var child in this._children) child.WriteTo(writer);
				writer.WriteFullEndElement();
			}
			else
			{
				writer.WriteEndElement();
			}
		}

		/// <summary>
		/// Converts to a System.Xml element, for callers that want a DOM
		/// </summary>
		public XmlElement ToXmlElement(XmlDocument document)
		{
			var element = document.CreateElement(this.Name);

			if (this._attributes != null)
			{
				foreach (var attribute in this._attributes)
				{
					var xmlAttribute = document.CreateAttribute(attribute.Key);
					xmlAttribute.Value = attribute.Value;
					element.Attributes.Append(xmlAttribute);
				}
			}

			if (this._children != null)
			{
				foreach (var child in this._children) element.AppendChild(child.ToXmlElement(document));
			}

			return element;
		}

		/// <summary>
		/// Formats a value as the DOM code did (string interpolation, current culture)
		/// </summary>
		internal static String Format<T>(T value) => $"{value}";

		/// <summary>
		/// An element with a "value" attribute, or null when the value is null or formats as empty
		/// (matching the old CreateElementWithValue)
		/// </summary>
		internal static DataForgeElement WithValue<T>(String name, T value)
		{
			if (value == null) return null;

			var text = Format(value);
			if (String.IsNullOrEmpty(text)) return null;

			var element = new DataForgeElement(name);
			element.AppendAttribute("value", text);
			return element;
		}

		/// <summary>
		/// An element wrapping a single child (the old CreateElementWithValue with an element value)
		/// </summary>
		internal static DataForgeElement Wrapping(String name, DataForgeElement child)
		{
			var element = new DataForgeElement(name);
			element.AppendChild(child);
			return element;
		}

		public override String ToString() => $"<{this.Name} />";
	}
}
