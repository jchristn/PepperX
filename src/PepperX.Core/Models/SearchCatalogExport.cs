namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A container's Query Engine catalog: its index definitions (as the <c>FT.CREATE</c> and <c>FT.ALTER</c> commands that
    /// made them), aliases, synonym groups, and dictionaries. A snapshot keeps one, taken when it is captured, so a clone,
    /// or a restore into a container the restore creates, gets the same indexes (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN10).
    /// The index contents are not kept: they are built again from the copied objects.
    /// </summary>
    public class SearchCatalogExport
    {
        #region Public-Members

        /// <summary>
        /// Format of this document.
        /// </summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>
        /// Indexes, in creation order.
        /// </summary>
        public List<SearchCatalogIndex> Indexes
        {
            get
            {
                return _Indexes;
            }
            set
            {
                _Indexes = value ?? new List<SearchCatalogIndex>();
            }
        }

        /// <summary>
        /// Dictionaries (<c>FT.DICTADD</c>), by name, each with its terms.
        /// </summary>
        public Dictionary<string, List<string>> Dictionaries
        {
            get
            {
                return _Dictionaries;
            }
            set
            {
                _Dictionaries = value ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// Whether the catalog holds nothing.
        /// </summary>
        public bool IsEmpty => _Indexes.Count == 0 && _Dictionaries.Count == 0;

        #endregion

        #region Private-Members

        private List<SearchCatalogIndex> _Indexes = new List<SearchCatalogIndex>();
        private Dictionary<string, List<string>> _Dictionaries = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SearchCatalogExport()
        {
        }

        #endregion
    }

    /// <summary>
    /// One index of a <see cref="SearchCatalogExport"/>.
    /// </summary>
    public class SearchCatalogIndex
    {
        #region Public-Members

        /// <summary>
        /// Index name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The <c>FT.CREATE</c> command as it was given, one base64 string per argument (argument 0 is <c>FT.CREATE</c>).
        /// </summary>
        public List<string> CreateArguments
        {
            get
            {
                return _CreateArguments;
            }
            set
            {
                _CreateArguments = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Each <c>FT.ALTER</c> command applied since, in order, one base64 string per argument.
        /// </summary>
        public List<List<string>> AlterArguments
        {
            get
            {
                return _AlterArguments;
            }
            set
            {
                _AlterArguments = value ?? new List<List<string>>();
            }
        }

        /// <summary>
        /// Aliases that name this index.
        /// </summary>
        public List<string> Aliases
        {
            get
            {
                return _Aliases;
            }
            set
            {
                _Aliases = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Synonym groups (<c>FT.SYNUPDATE</c>), by group id, each with its terms.
        /// </summary>
        public Dictionary<string, List<string>> SynonymGroups
        {
            get
            {
                return _SynonymGroups;
            }
            set
            {
                _SynonymGroups = value ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
            }
        }

        #endregion

        #region Private-Members

        private List<string> _CreateArguments = new List<string>();
        private List<List<string>> _AlterArguments = new List<List<string>>();
        private List<string> _Aliases = new List<string>();
        private Dictionary<string, List<string>> _SynonymGroups = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SearchCatalogIndex()
        {
        }

        #endregion
    }
}
