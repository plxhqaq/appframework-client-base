using System.ComponentModel;

namespace AppFramework.Entity.SysUserManage.Base
{
    public class PermissionInfo : INotifyPropertyChanged, IComparable<PermissionInfo>, IEquatable<PermissionInfo>
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public PermissionType Value { get; set; }
        public string Name { get => Value.Toi18nString(); }

        public PermissionInfo(PermissionType permissionType)
        {
            Value = permissionType;
            EntityStatics.LocalizationChanged += OnLocalizationChanged;
        }

        private void OnLocalizationChanged()
        {
            OnPropertyChanged(nameof(Name));
        }

        public int CompareTo(PermissionInfo? other)
        {
            return this.Value.CompareTo(other?.Value);
        }

        public bool Equals(PermissionInfo? other)
        {
            return this.Value.Equals(other?.Value);
        }

        public override bool Equals(object? obj)
        {
            return (obj is PermissionInfo permission) && permission.Value.Equals(this.Value);
        }

        public override int GetHashCode()
        {
            return this.Value.GetHashCode();
        }
    }
}
