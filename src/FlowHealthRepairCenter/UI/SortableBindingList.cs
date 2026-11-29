using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>BindingList that lets DataGridView sort by clicking column headers.</summary>
    public sealed class SortableBindingList<T> : BindingList<T>
    {
        private bool _isSorted;
        private ListSortDirection _direction;
        private PropertyDescriptor _property;

        public SortableBindingList(IEnumerable<T> items)
            : base(items.ToList())
        {
        }

        protected override bool SupportsSortingCore { get { return true; } }
        protected override bool IsSortedCore { get { return _isSorted; } }
        protected override ListSortDirection SortDirectionCore { get { return _direction; } }
        protected override PropertyDescriptor SortPropertyCore { get { return _property; } }

        protected override void ApplySortCore(PropertyDescriptor property, ListSortDirection direction)
        {
            var items = (List<T>)Items;
            var comparer = Comparer.DefaultInvariant;

            // Convention: a hidden "<Name>Rank" property sorts that column by meaning (e.g. Severity),
            // not alphabetically.
            var sortBy = TypeDescriptor.GetProperties(typeof(T)).Find(property.Name + "Rank", false) ?? property;

            items.Sort((a, b) =>
            {
                var x = sortBy.GetValue(a);
                var y = sortBy.GetValue(b);
                int result;
                if (x == null && y == null) result = 0;
                else if (x == null) result = -1;
                else if (y == null) result = 1;
                else if (x is string && y is string) result = string.Compare((string)x, (string)y, StringComparison.OrdinalIgnoreCase);
                else result = comparer.Compare(x, y);
                return direction == ListSortDirection.Ascending ? result : -result;
            });

            _property = property;
            _direction = direction;
            _isSorted = true;
            OnListChanged(new ListChangedEventArgs(ListChangedType.Reset, -1));
        }

        protected override void RemoveSortCore()
        {
            _isSorted = false;
            _property = null;
        }
    }
}
