using System.IO;
using Agrovent.DAL.Services;
using Agrovent.Infrastructure.Extensions;
using Agrovent.Infrastructure.Helpers;
using Agrovent.Services;
using Agrovent.ViewModels.Base;
using AgroventInfrastructure.Enums;
using AgroventInfrastructure.Helpers;
using Microsoft.Extensions.Logging;
using Xarial.XCad.Documents;
using Xarial.XCad.SolidWorks.Documents;

namespace Agrovent.ViewModels.Specification
{
    public class AGR_SimpleSpecificationComponent : BaseViewModel
    {
        private readonly IXComponent? _xComponent;
        private int _markerComponentId;

        #region CTOR

        public AGR_SimpleSpecificationComponent()
        {
        }

        public AGR_SimpleSpecificationComponent(IXComponent xComponent, int quantity)
        {
            _xComponent = xComponent;
            Name = Path.GetFileNameWithoutExtension(xComponent.ReferencedDocument.Path);
            ConfigName = xComponent.ReferencedConfiguration.Name;
            Quantity = quantity;

            if (xComponent.ReferencedDocument is IXDocument3D document)
            {
                PartNumber = document.AGR_ReadPartNumber() ?? "";
                var properties = document.Configurations.Active.Properties;
                Article = properties.AGR_TryGetProp(AGR_PropertyNames.Article)?.Value?.ToString() ?? "";

                var avaTypeValue = properties.AGR_TryGetProp(AGR_PropertyNames.AvaType)?.Value?.ToString();
                if (int.TryParse(avaTypeValue, out var avaTypeRaw)
                    && Enum.IsDefined(typeof(AGR_AvaType_e), avaTypeRaw))
                {
                    AvaType = (AGR_AvaType_e)avaTypeRaw;
                }

                ReadMarker(document);
            }
        }

        #endregion

        #region PROPS

        private string _name = "";
        public string Name
        {
            get => _name;
            set => Set(ref _name, value);
        }

        private string _configName = "";
        public string ConfigName
        {
            get => _configName;
            set => Set(ref _configName, value);
        }

        private string _partNumber = "";
        public string PartNumber
        {
            get => _partNumber;
            set
            {
                if (Set(ref _partNumber, value))
                    OnPropertyChanged(nameof(PartNumberOrArticle));
            }
        }

        private string _article = "";
        public string Article
        {
            get => _article;
            set
            {
                if (Set(ref _article, value))
                    OnPropertyChanged(nameof(PartNumberOrArticle));
            }
        }

        private AGR_AvaType_e _avaType = AGR_AvaType_e.NA;
        public AGR_AvaType_e AvaType
        {
            get => _avaType;
            set
            {
                if (Set(ref _avaType, value))
                    OnPropertyChanged(nameof(PartNumberOrArticle));
            }
        }

        public string PartNumberOrArticle => AvaType == AGR_AvaType_e.Purchased ? Article : PartNumber;

        private int _quantity;
        public int Quantity
        {
            get => _quantity;
            set => Set(ref _quantity, value);
        }

        private int _version;
        public int Version
        {
            get => _version;
            private set => Set(ref _version, value);
        }

        private int _maxVersion;
        public int MaxVersion
        {
            get => _maxVersion;
            private set => Set(ref _maxVersion, value);
        }

        private string? CurrentSavedFingerprint { get; set; }

        private bool _isSavedInDatabase;
        public bool IsSavedInDatabase
        {
            get => _isSavedInDatabase;
            private set => Set(ref _isSavedInDatabase, value);
        }

        private AGR_ComponentDbState_e _dbState = AGR_ComponentDbState_e.Local;
        public AGR_ComponentDbState_e DbState
        {
            get => _dbState;
            private set => Set(ref _dbState, value);
        }

        private AGR_EditState_e _editState = AGR_EditState_e.Unknown;
        public AGR_EditState_e EditState
        {
            get => _editState;
            private set
            {
                if (Set(ref _editState, value))
                    OnPropertyChanged(nameof(IsOnEdit));
            }
        }

        public bool IsOnEdit => EditState == AGR_EditState_e.EditingByMe
            || EditState == AGR_EditState_e.EditingByOther;

        #endregion

        #region METHODS

        public void SetDbInfo(AGR_EditComponentInfo? info)
        {
            CurrentSavedFingerprint = info?.LatestGeometryFingerprint;

            if (info == null)
            {
                IsSavedInDatabase = false;
                MaxVersion = 0;
                EditState = AGR_EditState_e.Unknown;
                RefreshDbState();
                return;
            }

            IsSavedInDatabase = true;
            MaxVersion = info.Version;
            EditState = info.State;

            // Без маркера, а также при маркере от другого компонента показываем последнюю версию БД.
            if (Version <= 0 || (_markerComponentId > 0 && _markerComponentId != info.ComponentId))
                Version = info.Version;

            if (string.IsNullOrWhiteSpace(Article) && info.Article.HasValue)
                Article = info.Article.Value.ToString();
            if (AvaType == AGR_AvaType_e.NA && info.AvaType != AGR_AvaType_e.NA)
                AvaType = info.AvaType;

            RefreshDbState();
        }

        public void RefreshDbState()
        {
            string? currentFingerprint = null;
            var savedFingerprint = CurrentSavedFingerprint;

            if (IsSavedInDatabase
                && EditState != AGR_EditState_e.EditingByMe
                && Version == MaxVersion
                && !string.IsNullOrWhiteSpace(savedFingerprint)
                && _xComponent?.ReferencedDocument is ISwDocument3D document
                && document.IsAlive)
            {
                try
                {
                    currentFingerprint = AGR_GeometryFingerprint.Compute(document, out _);
                }
                catch (Exception ex)
                {
                    AGR_ServiceContainer.GetService<ILogger<AGR_SimpleSpecificationComponent>>()?
                        .LogWarning(ex, "Не удалось вычислить отпечаток {PartNumber}; статус определён по версии", PartNumber);
                }
            }

            DbState = AGR_ComponentDbStateResolver.Resolve(
                IsSavedInDatabase,
                Version,
                MaxVersion,
                EditState,
                currentFingerprint,
                savedFingerprint);
        }

        private void ReadMarker(IXDocument3D document)
        {
            var markers = AGR_ServiceContainer.GetService<IAGR_MarkerService>();
            if (markers?.TryRead(document, out var marker, out _) == AGR_MarkerReadResult_e.Ok
                && marker != null
                && string.Equals(marker.PartNumber, PartNumber, StringComparison.Ordinal))
            {
                _markerComponentId = marker.ComponentId;
                Version = marker.Version;
            }
        }

        #endregion
    }
}
