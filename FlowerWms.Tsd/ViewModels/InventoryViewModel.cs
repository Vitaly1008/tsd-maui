using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowerWms.Tsd.Models;
using FlowerWms.Tsd.Services;
using FlowerWms.Tsd.Helpers;
using System.Collections.ObjectModel;
using Microsoft.Maui.Devices;

namespace FlowerWms.Tsd.ViewModels;

/// <summary>
/// ViewModel для страницы инвентаризации
/// </summary>
public partial class InventoryViewModel : BaseScannerViewModel
{
    // --- Общее состояние режимов ---
    [ObservableProperty]
    private bool _isInitialMode = true;

    [ObservableProperty]
    private bool _isLocationMode;

    [ObservableProperty]
    private bool _isBoxMode;

    [ObservableProperty]
    private bool _isInventoryActive;

    [ObservableProperty]
    private string _modeText = "Сканируйте локацию или коробку";

    // --- Режим 1: Просмотр и перемещение коробки ---
    [ObservableProperty]
    private Box? _selectedBox;

    [ObservableProperty]
    private string _selectedBoxLocationDisplay = "Не указана";

    [ObservableProperty]
    private bool _isWaitingForTargetLocation;

    [ObservableProperty]
    private string _targetLocation = string.Empty;

    [ObservableProperty]
    private bool _hasTargetLocation;

    // --- Режим 2: Просмотр локации ---
    [ObservableProperty]
    private string _currentLocation = string.Empty;

    [ObservableProperty]
    private string _currentLocationName = string.Empty;

    [ObservableProperty]
    private bool _hasLocationScanned;

    [ObservableProperty]
    private int _totalBoxesInLocation;

    [ObservableProperty]
    private int _totalQuantityInLocation;

    [ObservableProperty]
    private ObservableCollection<Box> _locationBoxes = new();

    // --- Режим 3: Инвентаризация локации ---
    [ObservableProperty]
    private ObservableCollection<Box> _foundBoxes = new();

    [ObservableProperty]
    private ObservableCollection<Box> _missingBoxes = new();

    [ObservableProperty]
    private int _foundCount;

    [ObservableProperty]
    private int _missingCount;

    [ObservableProperty]
    private bool _isMissingListExpanded = true;

    [ObservableProperty]
    private bool _isFoundListExpanded;

    [ObservableProperty]
    private bool _hasInventorySummary;

    [ObservableProperty]
    private string _inventorySummaryText = string.Empty;

    public event EventHandler? OperationCompleted;
    public event EventHandler? OperationCancelled;

    public InventoryViewModel(
        DatabaseHelper dbHelper,
        ApiService apiService,
        SyncQueueService syncQueueService,
        SyncService syncService,
        IBarcodeService barcodeService)
        : base(dbHelper, apiService, syncQueueService, syncService, barcodeService)
    {
        LocationBoxes = new ObservableCollection<Box>();
        FoundBoxes = new ObservableCollection<Box>();
        MissingBoxes = new ObservableCollection<Box>();
        SetStatus("Сканируйте локацию или коробку", "📷", Colors.Gray);
    }

    protected override async Task ProcessBarcode(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return;
        if (IsLoading) return;

        IsLoading = true;
        LastScannedBarcode = barcode.Trim();

        try
        {
            var (isLocation, normalizedLocationCode) = await IsLocationCodeAsync(LastScannedBarcode);

            // 1. Если мы в режиме просмотра коробки и ждём скан целевой локации для перемещения
            if (IsBoxMode && IsWaitingForTargetLocation)
            {
                if (!isLocation)
                {
                    SetError("Ожидается штрихкод локации! Отсканируйте ячейку склада.");
                    return;
                }

                await SelectTargetLocationAsync(normalizedLocationCode);
                return;
            }

            // 2. Если запущена инвентаризация конкретной локации
            if (IsInventoryActive)
            {
                if (isLocation)
                {
                    SetWarning("Идёт инвентаризация локации. Сканируйте коробки или нажмите «Завершить».", "⚠️", Colors.Orange);
                    return;
                }

                await ProcessInventoryBoxScanAsync(LastScannedBarcode);
                return;
            }

            // 3. Обычный режим (начальный / просмотр локации / просмотр коробки)
            if (isLocation)
            {
                await ProcessLocationScan(normalizedLocationCode);
            }
            else
            {
                await ProcessBoxScan(LastScannedBarcode);
            }
        }
        catch (Exception ex)
        {
            SetError($"Ошибка: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Проверяет, является ли ШК кодом локации (по формату A-01-01 или по таблице локаций в SQLite).
    /// </summary>
    private async Task<(bool IsLocation, string NormalizedCode)> IsLocationCodeAsync(string rawBarcode)
    {
        var normalizedCode = rawBarcode.Trim().ToUpperInvariant();

        if (TryParseLocationBarcode(normalizedCode, out var parsedCode))
        {
            return (true, parsedCode);
        }

        // Дополнительная проверка по локальному справочнику локаций (на случай нестандартных кодов вроде UNKNOWN)
        var cachedLocation = await _dbHelper.GetLocationByCode(normalizedCode);
        if (cachedLocation != null)
        {
            return (true, cachedLocation.code);
        }

        return (false, normalizedCode);
    }

    // ============================================================
    // 1. ПРОСМОТР И ПЕРЕМЕЩЕНИЕ КОРОБКИ
    // ============================================================

    private async Task ProcessBoxScan(string barcode)
    {
        var box = await FindBoxByBarcode(barcode);

        if (box == null)
        {
            SetError("Коробка не найдена на складе");
            return;
        }

        if (box.Status is BoxStatus.Shipped or BoxStatus.Empty or BoxStatus.Discarded)
        {
            SetError($"Коробка #{box.BoxNumber} имеет архивный статус ({box.Status})");
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsInitialMode = false;
            IsLocationMode = false;
            IsInventoryActive = false;
            IsBoxMode = true;

            SelectedBox = box;
            SelectedBoxLocationDisplay = string.IsNullOrWhiteSpace(box.LocationCode) || box.LocationCode == "UNKNOWN"
                ? "Не размещена (UNKNOWN)"
                : box.LocationCode;

            IsWaitingForTargetLocation = false;
            TargetLocation = string.Empty;
            HasTargetLocation = false;

            ModeText = $"Коробка #{box.BoxNumber}";
            SetStatus($"Отсканирована коробка #{box.BoxNumber}", "📦", Colors.Green);
        });

        Vibration.Vibrate(TimeSpan.FromMilliseconds(100));
    }

    private async Task<Box?> FindBoxByBarcode(string barcode)
    {
        var cachedBox = await _dbHelper.GetActiveBoxByBarcode(barcode)
                        ?? await _dbHelper.GetBoxByBarcode(barcode);
        if (cachedBox != null)
        {
            return BoxCacheToBox(cachedBox);
        }

        if (IsOnline)
        {
            try
            {
                var serverBox = await _apiService.GetBoxByBarcode(barcode)
                                ?? await _apiService.FindBoxByBarcode(barcode);
                if (serverBox != null)
                {
                    await SaveBoxToCache(serverBox);
                    return serverBox;
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"⚠️ Ошибка поиска коробки на сервере: {ex.Message}");
            }
        }

        return null;
    }

    [RelayCommand]
    public void StartMoveBox()
    {
        if (SelectedBox == null) return;

        IsWaitingForTargetLocation = true;
        TargetLocation = string.Empty;
        HasTargetLocation = false;
        ModeText = $"Перемещение коробки #{SelectedBox.BoxNumber}";
        SetStatus("Отсканируйте новую локацию", "📍", Colors.Blue);
    }

    private async Task SelectTargetLocationAsync(string locationCode)
    {
        if (SelectedBox == null) return;

        var cachedLoc = await _dbHelper.GetLocationByCode(locationCode);
        if (cachedLoc == null)
        {
            SetError($"Локация «{locationCode}» не найдена в справочнике");
            return;
        }

        if (cachedLoc.is_active == 0)
        {
            SetError($"Локация «{locationCode}» неактивна");
            return;
        }

        var currentLoc = SelectedBox.LocationCode ?? string.Empty;
        if (string.Equals(currentLoc, locationCode, StringComparison.OrdinalIgnoreCase))
        {
            SetWarning($"Коробка уже находится на локации {locationCode}", "⚠️", Colors.Orange);
            return;
        }

        TargetLocation = locationCode;
        HasTargetLocation = true;
        SetStatus($"Выбрана локация {locationCode}. Нажмите «Переместить»", "✅", Colors.Green);
        Vibration.Vibrate(TimeSpan.FromMilliseconds(100));
    }

    [RelayCommand]
    public async Task SetTargetLocation()
    {
        if (SelectedBox == null)
        {
            await Application.Current?.MainPage?.DisplayAlert(
                "Ошибка",
                "Сначала отсканируйте коробку",
                "OK");
            return;
        }

        var result = await Application.Current?.MainPage?.DisplayPromptAsync(
            "Целевая локация",
            $"Коробка #{SelectedBox.BoxNumber}\nТекущая: {SelectedBoxLocationDisplay}",
            "Выбрать",
            "Отмена",
            placeholder: "Например: A-01-01");

        if (string.IsNullOrWhiteSpace(result))
            return;

        await SelectTargetLocationAsync(result.Trim().ToUpperInvariant());
    }

    [RelayCommand]
    public async Task MoveBox()
    {
        if (SelectedBox == null || string.IsNullOrWhiteSpace(TargetLocation))
        {
            await Application.Current?.MainPage?.DisplayAlert(
                "Ошибка",
                "Сначала отсканируйте или укажите новую локацию",
                "OK");
            return;
        }

        IsLoading = true;

        try
        {
            var oldLocation = SelectedBox.LocationCode ?? "UNKNOWN";
            var newLocation = TargetLocation.Trim().ToUpperInvariant();

            var boxCache = await _dbHelper.GetBoxByBarcode(SelectedBox.Barcode);
            if (boxCache != null)
            {
                boxCache.location_code = newLocation;
                boxCache.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await _dbHelper.SaveBox(boxCache);
            }

            var payload = new
            {
                boxId = SelectedBox.Id,
                boxNumber = SelectedBox.BoxNumber,
                oldLocation = oldLocation,
                targetLocation = newLocation,
                locationCode = newLocation,
                barcode = SelectedBox.Barcode,
                operationType = "Move",
                timestamp = DateTime.UtcNow
            };

            await _syncQueueService.EnqueueAsync(
                operationType: "Move",
                barcode: SelectedBox.Barcode,
                payload: payload,
                deviceId: Constants.DeviceId);

            SelectedBox.LocationCode = newLocation;
            SelectedBoxLocationDisplay = newLocation;
            IsWaitingForTargetLocation = false;
            TargetLocation = string.Empty;
            HasTargetLocation = false;
            ModeText = $"Коробка #{SelectedBox.BoxNumber}";

            SetSuccess($"Коробка #{SelectedBox.BoxNumber} перемещена в {newLocation}");
        }
        catch (Exception ex)
        {
            SetError($"Не удалось переместить: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void CancelMove()
    {
        IsWaitingForTargetLocation = false;
        TargetLocation = string.Empty;
        HasTargetLocation = false;
        if (SelectedBox != null)
        {
            ModeText = $"Коробка #{SelectedBox.BoxNumber}";
            SetStatus($"Коробка #{SelectedBox.BoxNumber}", "📦", Colors.Green);
        }
    }

    // ============================================================
    // 2. ПРОСМОТР ЛОКАЦИИ
    // ============================================================

    private async Task ProcessLocationScan(string locationCode)
    {
        var cachedLocation = await _dbHelper.GetLocationByCode(locationCode);
        if (cachedLocation == null && !IsOnline)
        {
            SetError($"Локация «{locationCode}» не найдена в кэше");
            return;
        }

        var cachedBoxes = await _dbHelper.GetBoxesByLocation(locationCode);
        var boxes = cachedBoxes.Select(BoxCacheToBox).OrderBy(b => b.BoxNumber).ToList();

        // Если локально нет коробок и есть интернет — пробуем подтянуть с сервера
        if (boxes.Count == 0 && IsOnline)
        {
            try
            {
                var serverBoxes = await _apiService.GetBoxesByLocation(locationCode);
                if (serverBoxes.Count > 0)
                {
                    foreach (var box in serverBoxes)
                    {
                        await SaveBoxToCache(box);
                    }
                    boxes = serverBoxes.OrderBy(b => b.BoxNumber).ToList();
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"⚠️ Ошибка получения коробок с сервера: {ex.Message}");
            }
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsInitialMode = false;
            IsBoxMode = false;
            IsInventoryActive = false;
            IsLocationMode = true;

            CurrentLocation = locationCode;
            CurrentLocationName = cachedLocation?.name ?? locationCode;
            HasLocationScanned = true;
            HasInventorySummary = false;
            InventorySummaryText = string.Empty;

            LocationBoxes.Clear();
            foreach (var box in boxes)
            {
                LocationBoxes.Add(box);
            }

            TotalBoxesInLocation = boxes.Count;
            TotalQuantityInLocation = boxes.Sum(b => b.CurrentQuantity > 0 ? b.CurrentQuantity : b.Quantity);

            ModeText = $"Локация: {locationCode}";
            SetStatus($"Локация {locationCode}: {TotalBoxesInLocation} кор. ({TotalQuantityInLocation} шт.)", "📍", Colors.Blue);
        });

        Vibration.Vibrate(TimeSpan.FromMilliseconds(100));
    }

    [RelayCommand]
    public async Task RefreshLocation()
    {
        if (string.IsNullOrEmpty(CurrentLocation))
        {
            SetWarning("Сначала отсканируйте локацию", "⚠️", Colors.Orange);
            return;
        }

        IsLoading = true;
        try
        {
            await ProcessLocationScan(CurrentLocation);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ============================================================
    // 3. ИНВЕНТАРИЗАЦИЯ ЛОКАЦИИ
    // ============================================================

    [RelayCommand]
    public void StartLocationInventory()
    {
        if (string.IsNullOrEmpty(CurrentLocation))
        {
            SetError("Сначала отсканируйте локацию");
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsLocationMode = false;
            IsBoxMode = false;
            IsInitialMode = false;
            IsInventoryActive = true;

            HasInventorySummary = false;
            InventorySummaryText = string.Empty;

            FoundBoxes.Clear();
            MissingBoxes.Clear();

            foreach (var box in LocationBoxes.OrderBy(b => b.BoxNumber))
            {
                MissingBoxes.Add(box);
            }

            FoundCount = 0;
            MissingCount = MissingBoxes.Count;
            IsMissingListExpanded = true;
            IsFoundListExpanded = false;

            ModeText = $"Инвентаризация: {CurrentLocation}";
            SetStatus($"Сканируйте коробки на локации {CurrentLocation}", "📋", Colors.Blue);
        });
    }

    private async Task ProcessInventoryBoxScanAsync(string barcode)
    {
        // 1. Уже отсканирована в текущей сессии?
        var alreadyFound = FoundBoxes.FirstOrDefault(b => b.Barcode == barcode);
        if (alreadyFound != null)
        {
            SetWarning($"Коробка #{alreadyFound.BoxNumber} уже отсканирована!", "⚠️", Colors.Orange);
            return;
        }

        // 2. Есть в списке ожидаемых на этой локации?
        var expectedBox = MissingBoxes.FirstOrDefault(b => b.Barcode == barcode);
        if (expectedBox != null)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                MissingBoxes.Remove(expectedBox);
                FoundBoxes.Insert(0, expectedBox);

                FoundCount = FoundBoxes.Count;
                MissingCount = MissingBoxes.Count;

                SetSuccess($"Найдена коробка #{expectedBox.BoxNumber} ({FoundCount}/{TotalBoxesInLocation})");
            });
            return;
        }

        // 3. Чужая коробка — проверяем по базе, где она числится
        var foreignBox = await FindBoxByBarcode(barcode);
        if (foreignBox != null)
        {
            var expectedLoc = string.IsNullOrWhiteSpace(foreignBox.LocationCode) || foreignBox.LocationCode == "UNKNOWN"
                ? "не размещена (UNKNOWN)"
                : foreignBox.LocationCode;

            SetWarning(
                $"Чужая коробка #{foreignBox.BoxNumber} ({foreignBox.ProductName})! По базе числится в: {expectedLoc}",
                "⚠️",
                Colors.Orange);
            return;
        }

        // 4. Неизвестный штрихкод
        SetError("Коробка не найдена в базе склада");
    }

    [RelayCommand]
    public void ToggleMissingList()
    {
        IsMissingListExpanded = !IsMissingListExpanded;
    }

    [RelayCommand]
    public void ToggleFoundList()
    {
        IsFoundListExpanded = !IsFoundListExpanded;
    }

    [RelayCommand]
    public async Task FinishLocationInventory()
    {
        if (!IsInventoryActive) return;

        var missingList = MissingBoxes.ToList();

        if (missingList.Count > 0)
        {
            var confirm = await Application.Current?.MainPage?.DisplayAlert(
                "Завершение инвентаризации",
                $"Не найдено коробок: {missingList.Count} из {TotalBoxesInLocation}.\nЗавершить и отправить расхождения в журнал ошибок?",
                "Да, завершить",
                "Продолжить поиск");

            if (confirm != true)
                return;
        }

        IsLoading = true;

        try
        {
            if (missingList.Count > 0)
            {
                var payload = new
                {
                    locationCode = CurrentLocation,
                    totalExpected = TotalBoxesInLocation,
                    foundCount = FoundCount,
                    missingCount = missingList.Count,
                    missingBoxes = missingList.Select(b => new
                    {
                        boxId = b.Id,
                        barcode = b.Barcode,
                        boxNumber = b.BoxNumber,
                        productName = b.ProductName,
                        grade = b.Grade,
                        quantity = b.CurrentQuantity > 0 ? b.CurrentQuantity : b.Quantity
                    }).ToList(),
                    timestamp = DateTime.UtcNow
                };

                await _syncQueueService.EnqueueAsync(
                    operationType: "InventoryMissing",
                    barcode: CurrentLocation,
                    payload: payload,
                    deviceId: Constants.DeviceId);

                var lines = missingList.Select(b =>
                    $"• Коробка #{b.BoxNumber} — {b.ProductName} ({b.CurrentQuantity} шт.)");

                InventorySummaryText =
                    $"Инвентаризация локации {CurrentLocation} завершена.\n" +
                    $"Найдено: {FoundCount} из {TotalBoxesInLocation}. Не найдено: {missingList.Count}.\n\n" +
                    $"Ненайденные коробки (переданы в «Ошибки» при синхронизации):\n" +
                    string.Join("\n", lines);

                HasInventorySummary = true;
                SetWarning($"Завершено с расхождениями: не найдено {missingList.Count} кор.", "⚠️", Colors.Orange);
            }
            else
            {
                InventorySummaryText =
                    $"Инвентаризация локации {CurrentLocation} завершена успешно!\n" +
                    $"Все коробки ({FoundCount} из {TotalBoxesInLocation}) найдены на месте.";

                HasInventorySummary = true;
                SetSuccess($"Инвентаризация {CurrentLocation} завершена без расхождений!");
            }

            IsInventoryActive = false;
            IsLocationMode = true;
            ModeText = $"Локация: {CurrentLocation}";
        }
        catch (Exception ex)
        {
            SetError($"Ошибка завершения инвентаризации: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task CancelLocationInventory()
    {
        var confirm = await Application.Current?.MainPage?.DisplayAlert(
            "Отмена инвентаризации",
            "Отменить текущую проверку локации?",
            "Да",
            "Нет");

        if (confirm != true) return;

        IsInventoryActive = false;
        IsLocationMode = true;
        HasInventorySummary = false;
        ModeText = $"Локация: {CurrentLocation}";
        SetStatus($"Локация: {CurrentLocation}", "📍", Colors.Blue);
    }

    // ============================================================
    // ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ
    // ============================================================

    [RelayCommand]
    public async Task CancelOperation()
    {
        if (IsInventoryActive)
        {
            var confirm = await Application.Current?.MainPage?.DisplayAlert(
                "Выход",
                "Инвентаризация локации не завершена. Выйти?",
                "Да",
                "Нет");
            if (confirm != true) return;
        }

        StopScanner();
        OperationCancelled?.Invoke(this, EventArgs.Empty);
    }

    private static Box BoxCacheToBox(BoxCache cached)
    {
        return new Box
        {
            Id = cached.box_id,
            Barcode = cached.barcode,
            BoxNumber = cached.box_number,
            ProductId = cached.product_id,
            ProductName = cached.product_name,
            ProductEan13 = cached.product_ean13,
            CurrentQuantity = cached.current_quantity,
            InitialQuantity = cached.initial_quantity,
            Grade = cached.grade,
            LocationCode = cached.location_code,
            OrderId = cached.order_id,
            Status = cached.status,
            CreatedAt = cached.created_at,
            UpdatedAt = cached.updated_at
        };
    }

    protected override async Task SaveBoxToCache(Box box)
    {
        var boxCache = new BoxCache
        {
            barcode = box.Barcode,
            box_id = box.Id,
            box_number = box.BoxNumber,
            grade = box.Grade,
            initial_quantity = box.InitialQuantity > 0 ? box.InitialQuantity : box.Quantity,
            current_quantity = box.CurrentQuantity > 0 ? box.CurrentQuantity : box.Quantity,
            product_id = box.ProductId,
            product_name = box.ProductName,
            product_ean13 = box.ProductEan13,
            location_code = box.LocationCode ?? "UNKNOWN",
            order_id = box.OrderId,
            status = box.Status,
            created_at = box.CreatedAt,
            updated_at = box.UpdatedAt
        };
        await _dbHelper.SaveBox(boxCache);
    }
}
