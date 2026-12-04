using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowerWms.Tsd.Helpers;
using FlowerWms.Tsd.Models;
using FlowerWms.Tsd.Services;

namespace FlowerWms.Tsd.ViewModels;

/// <summary>
/// ViewModel для страницы отгрузки коробок:
/// - По умолчанию: Обычная отгрузка (без заказа) — полная/частичная по алгоритму п.3 + выбор получателя
/// - По заказу: Отгрузка по плановому заказу (Reserved) с контролем План/Факт
/// </summary>
public partial class ShippingViewModel : BaseOperationViewModel
{
    private Box? _currentSelectedBox;

    // ===== РЕЖИМ: ОБЫЧНАЯ ОТГРУЗКА (ПО УМОЛЧАНИЮ) / ПО ЗАКАЗУ =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRegularMode))]
    [NotifyPropertyChangedFor(nameof(CanSelectOrder))]
    [NotifyPropertyChangedFor(nameof(ShowOrderLinesBlock))]
    [NotifyPropertyChangedFor(nameof(ConfirmButtonText))]
    private bool _isOrderMode = false;

    public bool IsRegularMode => !IsOrderMode;

    public bool CanSelectOrder => IsOrderMode && ScannedBoxes.Count == 0;

    public bool ShowOrderLinesBlock => IsOrderMode && SelectedOrder != null;

    public string ConfirmButtonText => IsOrderMode
        ? "✅ Завершить отгрузку по заказу"
        : "✅ Отгрузить коробки";

    // ===== ПОЛУЧАТЕЛИ (ДЛЯ ОБЫЧНОЙ ОТГРУЗКИ) =====
    [ObservableProperty]
    private ObservableCollection<Customer> _availableCustomers = new();

    [ObservableProperty]
    private Customer? _selectedCustomer;

    [ObservableProperty]
    private string _shipmentComment = string.Empty;

    // ===== ПЛАНОВЫЕ ЗАКАЗЫ (RESERVED) =====
    [ObservableProperty]
    private ObservableCollection<Order> _availableOrders = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedOrder))]
    [NotifyPropertyChangedFor(nameof(ShowOrderLinesBlock))]
    private Order? _selectedOrder;

    public bool HasSelectedOrder => SelectedOrder != null;

    [ObservableProperty]
    private ObservableCollection<OrderLine> _orderLines = new();

    // ===== ПОЛНАЯ / ЧАСТИЧНАЯ ОТГРУЗКА (АЛГОРИТМ П. 3) =====
    [ObservableProperty]
    private int _shipQuantity;

    [ObservableProperty]
    private int _maxQuantity;

    [ObservableProperty]
    private bool _isFullShipmentMode = true;

    [ObservableProperty]
    private bool _isPartialShipmentMode;

    [ObservableProperty]
    private bool _canPartialShip;

    [ObservableProperty]
    private string _shipQuantityDisplay = "0";

    [ObservableProperty]
    private string _shipModeDescription = "Полная отгрузка (вся коробка)";

    [ObservableProperty]
    private bool _isQuantityExceeded;

    [ObservableProperty]
    private bool _hasAvailabilityWarning;

    [ObservableProperty]
    private string _availabilityWarning = string.Empty;

    [ObservableProperty]
    private string _shipModeText = "Полная";

    [ObservableProperty]
    private Color _shipModeColor = Colors.Green;

    [ObservableProperty]
    private int _totalScannedPieces;
	
	[ObservableProperty]
    private ObservableCollection<OrderBoxDto> _orderBoxes = new();
    public bool ShowOrderBoxesBlock => IsOrderMode && SelectedOrder != null && OrderBoxes.Count > 0;


    public ShippingViewModel(
        DatabaseHelper dbHelper,
        ApiService apiService,
        SyncQueueService syncQueueService,
        SyncService syncService,
        IBarcodeService barcodeService)
        : base("Shipping", dbHelper, apiService, syncQueueService, syncService, barcodeService)
    {
    }

    protected override async Task OnInitialized()
    {
        await LoadCachedDirectoriesAsync();
    }

    [RelayCommand]
    public async Task LoadCachedDirectoriesAsync()
    {
        try
        {
            var cachedCustomers = await _dbHelper.GetActiveCustomers();
            var customersList = cachedCustomers
                .Select(Customer.FromCache)
                .ToList();

            AvailableCustomers = new ObservableCollection<Customer>(customersList);

            if (SelectedCustomer == null || !AvailableCustomers.Any(c => c.Id == SelectedCustomer.Id))
            {
                SelectedCustomer = AvailableCustomers.FirstOrDefault(c =>
                    string.Equals(c.Name?.Trim(), "Розничный покупатель", StringComparison.OrdinalIgnoreCase))
                    ?? AvailableCustomers.FirstOrDefault();
            }

            var cachedOrders = await _dbHelper.GetReservedOrdersWithLines();
            AvailableOrders = new ObservableCollection<Order>(cachedOrders);
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка загрузки справочников из SQLite: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RefreshFromServerAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            IsOnline = await _syncService.CheckInternetManual();
            if (!IsOnline)
            {
                SetWarning("Нет связи с сервером. Используются данные из локального кэша.", "📴", Colors.Orange);
                return;
            }

            await _syncService.RefreshLocalCacheFromServer();
            await LoadCachedDirectoriesAsync();
            SetSuccess("Данные обновлены с сервера");
        }
        catch (Exception ex)
        {
            SetError($"Ошибка обновления: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task SwitchToRegularMode()
    {
        if (IsRegularMode) return;

        if (ScannedBoxes.Count > 0)
        {
            var confirm = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Смена режима",
                "Список отсканированных коробок будет очищен. Продолжить?",
                "Да", "Нет");
            if (confirm != true) return;
            ClearSession();
        }

        IsOrderMode = false;
        SelectedOrder = null;
        OrderLines.Clear();
        OnPropertyChanged(nameof(CanSelectOrder));
        SetStatus("Обычная отгрузка (без заказа)", "📦", Colors.Gray);
    }

    [RelayCommand]
    public async Task SwitchToOrderMode()
    {
        if (IsOrderMode) return;

        if (ScannedBoxes.Count > 0)
        {
            var confirm = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Смена режима",
                "Список отсканированных коробок будет очищен. Продолжить?",
                "Да", "Нет");
            if (confirm != true) return;
            ClearSession();
        }

        IsOrderMode = true;
        CanPartialShip = false;
        IsPartialShipmentMode = false;
        IsFullShipmentMode = true;
        OnPropertyChanged(nameof(CanSelectOrder));

        if (AvailableOrders.Count == 0)
        {
            SetWarning("Нет активных заказов (Reserved) в кэше. Выполните синхронизацию.", "⚠️", Colors.Orange);
        }
        else
        {
            SetStatus("Выберите заказ и сканируйте коробки", "📋", Colors.Blue);
        }
    }

    partial void OnSelectedOrderChanged(Order? value)
    {
        OrderLines.Clear();
        OrderBoxes.Clear();
        OnPropertyChanged(nameof(ShowOrderBoxesBlock));
        if (value == null) return;

        foreach (var line in value.Lines)
        {
            line.ScannedQuantity = 0;
            line.ScannedBoxesCount = 0;
            OrderLines.Add(line);
        }

        foreach (var box in value.Boxes)
        {
            box.IsScanned = false;
            OrderBoxes.Add(box);
        }

        OnPropertyChanged(nameof(ShowOrderBoxesBlock));
        OrderNumber = value.Number;
        OrderId = value.Id;
        SetStatus($"Заказ {value.Number}: сканируйте коробки", "📦", Colors.Blue);
    }

    partial void OnShipQuantityDisplayChanged(string value)
    {
        if (!IsPartialShipmentMode) return;

        if (string.IsNullOrWhiteSpace(value))
        {
            ShipQuantity = 0;
            ValidateQuantity();
            return;
        }

        if (int.TryParse(value, out int parsed))
        {
            ShipQuantity = Math.Max(0, parsed);
            ValidateQuantity();
        }
    }

    protected override async Task ProcessBoxScan(string barcode)
    {
        if (IsLoading) return;
        IsLoading = true;

        try
        {
            if (IsOrderMode && SelectedOrder == null)
            {
                SetError("Сначала выберите плановый заказ из списка");
                return;
            }

            if (ScannedBoxes.Any(b => b.Barcode == barcode))
            {
                SetError("Коробка уже отсканирована в этой сессии");
                return;
            }

            if (!TryParseBoxBarcode(barcode, out var ean13, out _, out _, out _, out var boxNumber))
            {
                SetError("Некорректный формат штрихкода");
                return;
            }

            // 3.3. Проверка наличия в локальной БД
            var cachedBox = await _dbHelper.GetActiveBoxByBarcode(barcode);
            if (cachedBox == null)
            {
                SetError($"Коробка #{boxNumber} не найдена в локальной БД");
                return;
            }

            var box = Box.FromCache(cachedBox);
            Logger.Info($"📦 Коробка найдена в локальной БД: #{box.BoxNumber}, остаток: {box.CurrentQuantity}, статус: {box.Status}");

            // 3.3.2. Проверка статуса
            if (box.Status == BoxStatus.Draft)
            {
                SetError($"Коробка #{boxNumber} не активирована (Draft)");
                return;
            }

            if (box.Status == BoxStatus.Shipped ||
                box.Status == BoxStatus.Empty ||
                box.Status == BoxStatus.Discarded)
            {
                SetError($"Коробка #{boxNumber} не найдена");
                return;
            }

            // 3.4. Количество из локальной БД
            int availableQuantity = box.CurrentQuantity;
            if (availableQuantity <= 0)
            {
                SetError($"Коробка #{boxNumber} пуста (остаток: 0)");
                return;
            }

            if (string.IsNullOrEmpty(box.ProductName))
            {
                box.ProductName = await GetProductName(box.ProductEan13);
            }

			// ===== ПРОВЕРКИ ДЛЯ РЕЖИМА "ПО ЗАКАЗУ" =====
            if (IsOrderMode && SelectedOrder != null)
            {
                // Блокируем коробки, зарезервированные под ДРУГОЙ заказ
                if (!string.IsNullOrWhiteSpace(box.OrderId) &&
                    !string.Equals(box.OrderId, SelectedOrder.Id, StringComparison.OrdinalIgnoreCase))
                {
                    SetError($"Коробка #{boxNumber} зарезервирована под другой заказ!");
                    return;
                }

                // Если в вебе к заказу привязаны конкретные коробки — проверяем, что отсканирована одна из них
                var reservedOrderBox = OrderBoxes.FirstOrDefault(ob =>
                    string.Equals(ob.Barcode, box.Barcode, StringComparison.OrdinalIgnoreCase));

                if (OrderBoxes.Count > 0 && reservedOrderBox == null)
                {
                    var expectedNumbers = string.Join(", ", OrderBoxes.Where(b => !b.IsScanned).Select(b => $"#{b.BoxNumber}"));
                    SetError($"Коробка #{boxNumber} не привязана к заказу {SelectedOrder.Number}. Ожидаются: {expectedNumbers}");
                    return;
                }

                // Проверка соответствия товара и сорта
                var matchingLine = OrderLines.FirstOrDefault(l =>
                    (!string.IsNullOrEmpty(box.ProductId) && string.Equals(l.ProductId, box.ProductId, StringComparison.OrdinalIgnoreCase) ||
                     !string.IsNullOrEmpty(box.ProductEan13) && l.Ean13 == box.ProductEan13) &&
                    string.Equals(l.Grade, box.Grade, StringComparison.OrdinalIgnoreCase));

                if (matchingLine == null)
                {
                    SetError($"Товар «{box.ProductName}» (сорт {box.Grade}) отсутствует в заказе {SelectedOrder.Number}");
                    return;
                }

                int remainingPlan = matchingLine.PlannedQuantity - matchingLine.ScannedQuantity;
                if (remainingPlan <= 0)
                {
                    SetError($"Позиция «{matchingLine.ProductName}» ({matchingLine.GradeDisplay}) уже полностью собрана ({matchingLine.PlannedQuantity} шт.)!");
                    return;
                }

                int qtyToTake = reservedOrderBox != null
                    ? Math.Min(reservedOrderBox.EffectiveQuantity, remainingPlan)
                    : Math.Min(box.CurrentQuantity, remainingPlan);

                // Сохраняем фактическое списываемое количество в объект сессии для корректного подсчёта
                box.CurrentQuantity = qtyToTake;
                matchingLine.ScannedQuantity += qtyToTake;
                matchingLine.ScannedBoxesCount += 1;

                if (reservedOrderBox != null)
                {
                    reservedOrderBox.IsScanned = true;
                }

                AddBoxToList(box);
                RecalculateTotals();
                return;
            }
            // ===== ПРОВЕРКИ ДЛЯ ОБЫЧНОЙ ОТГРУЗКИ (АЛГОРИТМ П. 3) =====
            if (box.Status == BoxStatus.Reserved)
            {
                SetWarning($"Коробка #{boxNumber} зарезервирована", "⚠️", Colors.Orange);
            }
            var pendingCount = await _syncQueueService.GetPendingCount();
            if (pendingCount > 0 && box.Status != BoxStatus.Reserved)
            {
                SetWarning($"Есть несинхронизированные операции ({pendingCount}). Данные могут быть неактуальны.", "⚠️", Colors.Orange);
            }
            _currentSelectedBox = box;
            MaxQuantity = availableQuantity;
            BoxNumberDisplay = box.BoxNumber.ToString();
            AddBoxToList(box);
            UpdateModes();
            RecalculateTotals();
        }
        catch (Exception ex)
        {
            SetError($"Ошибка: {ex.Message}");
            Logger.Error($"Ошибка сканирования: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }
    private void UpdateModes()
    {
        if (IsOrderMode)
        {
            CanPartialShip = false;
            IsFullShipmentMode = true;
            IsPartialShipmentMode = false;
            return;
        }
        if (ScannedBoxes.Count > 1)
        {
            CanPartialShip = false;
            IsFullShipmentMode = true;
            IsPartialShipmentMode = false;
            ShipQuantity = ScannedBoxes.Sum(b => b.CurrentQuantity);
            ShipQuantityDisplay = ShipQuantity.ToString();
            ShipModeDescription = "Полная отгрузка (все коробки)";
            ShipModeText = "Полная";
            ShipModeColor = Colors.Green;
        }
        else if (ScannedBoxes.Count == 1)
        {
            CanPartialShip = true;
            if (!IsPartialShipmentMode)
            {
                IsFullShipmentMode = true;
                ShipQuantity = _currentSelectedBox?.CurrentQuantity ?? 0;
                ShipQuantityDisplay = ShipQuantity.ToString();
                ShipModeDescription = "Полная отгрузка (вся коробка)";
                ShipModeText = "Полная";
                ShipModeColor = Colors.Green;
            }
        }
        else
        {
            CanPartialShip = false;
            IsFullShipmentMode = true;
            IsPartialShipmentMode = false;
            ShipQuantity = 0;
            ShipQuantityDisplay = "0";
            ShipModeDescription = "Полная отгрузка";
            ShipModeText = "Полная";
            ShipModeColor = Colors.Green;
        }
    }
    [RelayCommand]
    public void SetFullShipment()
    {
        if (!CanPartialShip && ScannedBoxes.Count > 1) return;
        IsFullShipmentMode = true;
        IsPartialShipmentMode = false;
        ShipQuantity = _currentSelectedBox?.CurrentQuantity ?? ScannedBoxes.Sum(b => b.CurrentQuantity);
        ShipQuantityDisplay = ShipQuantity.ToString();
        ShipModeDescription = ScannedBoxes.Count > 1
        ? "Полная отгрузка (все коробки)"
        : "Полная отгрузка (вся коробка)";
        ShipModeText = "Полная";
        ShipModeColor = Colors.Green;
        IsQuantityExceeded = false;
        HasAvailabilityWarning = false;
        AvailabilityWarning = string.Empty;
    }
    [RelayCommand]
    public async Task SetPartialShipment()
    {
        if (!CanPartialShip)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            "Информация",
            "Частичная отгрузка доступна только для одной коробки",
            "OK"
            );
            return;
        }
        IsFullShipmentMode = false;
        IsPartialShipmentMode = true;
        ShipQuantity = _currentSelectedBox?.CurrentQuantity ?? 0;
        ShipQuantityDisplay = ShipQuantity.ToString();
        ShipModeDescription = "Частичная отгрузка (укажите количество)";
        ShipModeText = "Частичная";
        ShipModeColor = Colors.Orange;
        ValidateQuantity();
    }
    [RelayCommand]
    public void IncreaseQuantity()
    {
        if (!IsPartialShipmentMode || _currentSelectedBox == null) return;
        if (ShipQuantity < _currentSelectedBox.CurrentQuantity)
        {
            ShipQuantity++;
            ShipQuantityDisplay = ShipQuantity.ToString();
            ValidateQuantity();
        }
    }
    [RelayCommand]
    public void DecreaseQuantity()
    {
        if (!IsPartialShipmentMode || _currentSelectedBox == null) return;
        if (ShipQuantity > 1)
        {
            ShipQuantity--;
            ShipQuantityDisplay = ShipQuantity.ToString();
            ValidateQuantity();
        }
    }
    private void ValidateQuantity()
    {
        if (ShipQuantity > MaxQuantity && MaxQuantity > 0)
        {
            IsQuantityExceeded = true;
            HasAvailabilityWarning = true;
            AvailabilityWarning = $"Указано {ShipQuantity} шт., доступно {MaxQuantity} шт.";
        }
        else
        {
            IsQuantityExceeded = false;
            HasAvailabilityWarning = false;
            AvailabilityWarning = string.Empty;
        }
    }
    public override async Task ConfirmOperation()
    {
        if (ScannedBoxes.Count == 0)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            "Внимание",
            "Нет коробок для отгрузки",
            "OK"
            );
            return;
        }
        if (IsOrderMode)
        {
            await ConfirmOrderShipmentAsync();
        }
        else
        {
            await ConfirmRegularShipmentAsync();
        }
    }
    // ============================================================
    // 1. ОБЫЧНАЯ ОТГРУЗКА (СТРОГО ПО АЛГОРИТМУ П. 3.5 – 3.10)
    // ============================================================
    private async Task ConfirmRegularShipmentAsync()
    {
        if (IsPartialShipmentMode && ShipQuantity <= 0)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            "Ошибка",
            "Укажите количество для отгрузки",
            "OK"
            );
            return;
        }
        if (IsPartialShipmentMode && ShipQuantity > MaxQuantity)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            "Ошибка",
            $"Нельзя отгрузить больше {MaxQuantity} шт.",
            "OK"
            );
            return;
        }
        IsLoading = true;
        bool operationSucceeded = false;
        var boxes = ScannedBoxes.ToList();
        int shippedCount = 0;
        int partialCount = 0;
        int localCount = 0;
        int totalShippedQuantity = 0;
        var errors = new List<string>();
        var selectedCustomerId = string.IsNullOrWhiteSpace(SelectedCustomer?.Id) ? null : SelectedCustomer.Id;
        var comment = string.IsNullOrWhiteSpace(ShipmentComment) ? null : ShipmentComment.Trim();
        try
        {
            for (int i = 0; i < boxes.Count; i++)
            {
                var box = boxes[i];
                int quantityToShip;
                bool isFullShipment;
                if (i == boxes.Count - 1 && IsPartialShipmentMode && CanPartialShip)
                {
                    quantityToShip = ShipQuantity;
                    isFullShipment = false;
                }
                else
                {
                    quantityToShip = box.CurrentQuantity;
                    isFullShipment = true;
                }
                if (quantityToShip <= 0) continue;
                if (quantityToShip > box.CurrentQuantity) quantityToShip = box.CurrentQuantity;
                try
                {
                    await SaveLocalShipment(box, quantityToShip, isFullShipment, selectedCustomerId, comment);
                    localCount++;
                    totalShippedQuantity += quantityToShip;
                    if (isFullShipment)
                        shippedCount++;
                    else
                        partialCount++;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Ошибка отгрузки коробки #{box.BoxNumber}: {ex.Message}");
                    errors.Add($"#{box.BoxNumber}: {ex.Message}");
                }
            }
            var pendingCount = await _syncQueueService.GetPendingCount();
            var message = $"Обработано {boxes.Count} коробок.\n" +
            $"Всего отгружено: {totalShippedQuantity} шт.\n\n";
            if (shippedCount > 0) message += $"✅ Полностью отгружено: {shippedCount}\n";
            if (partialCount > 0) message += $"✂️ Частично отгружено: {partialCount}\n";
            if (localCount > 0) message += $"📴 Сохранено локально: {localCount}\n";
            if (errors.Any()) message += $"\n⚠️ Ошибки:\n{string.Join("\n", errors)}";
            if (pendingCount > 0)
            {
                message += $"\n\n📤 Ожидает синхронизации: {pendingCount} операций.\n" +
                $"Синхронизируйте вручную в разделе 'Очередь'.";
            }
            else
            {
                message += "\n\n✅ Все операции синхронизированы!";
            }
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            errors.Any() ? "Внимание" : "Успешно",
            message,
            "OK"
            );
            operationSucceeded = true;
        }
        catch (Exception ex)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
            "Ошибка",
            $"Не удалось выполнить отгрузку: {ex.Message}",
            "OK"
            );
        }
        finally
        {
            IsLoading = false;
        }
        if (operationSucceeded)
        {
            ShipmentComment = string.Empty;
            ClearSession();
            OnOperationCompleted();
        }
    }
    private async Task SaveLocalShipment(
    Box box,
    int quantityToShip,
    bool isFullShipment,
    string? customerId = null,
    string? comment = null)
    {
        if (quantityToShip <= 0)
        {
            Logger.Warning($"⚠️ Попытка отгрузки с quantity=0 для #{box.BoxNumber}");
            return;
        }
        if (quantityToShip > box.CurrentQuantity)
        {
            Logger.Warning($"⚠️ quantityToShip ({quantityToShip}) > CurrentQuantity ({box.CurrentQuantity}). Корректируем.");
            quantityToShip = box.CurrentQuantity;
            isFullShipment = true;
        }
        var operationTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var operationTimeUtc = DateTimeOffset.FromUnixTimeMilliseconds(operationTimeMs).UtcDateTime;
        int newQuantity = box.CurrentQuantity - quantityToShip;
        BoxStatus newStatus;
        // 3.6. Рассчитать новый статус:
        // Полная отгрузка → Shipped (кол-во = 0)
        // Частичная, new_quantity == 0 → Empty
        // Частичная, new_quantity > 0 → Active
        if (isFullShipment)
        {
            newStatus = BoxStatus.Shipped;
            newQuantity = 0;
        }
        else
        {
            if (newQuantity == 0)
                newStatus = BoxStatus.Empty;
            else
                newStatus = BoxStatus.Active;
        }
        // 3.7. Сохранить в локальную БД
        if (newStatus == BoxStatus.Shipped ||
        newStatus == BoxStatus.Empty ||
        newStatus == BoxStatus.Discarded)
        {
            await _dbHelper.DeleteBoxByBarcode(box.Barcode);
            Logger.Info($"🗑️ Удалена архивная коробка из кэша: {box.Barcode} (status={newStatus})");
        }
        else
        {
            await _dbHelper.ForceUpdateBoxStatus(
            barcode: box.Barcode,
            newStatus: newStatus,
            newQuantity: newQuantity,
            operationTime: operationTimeMs
            );
        }
        // 3.9. Создать транзакцию в Queue (тип: Shipping)
        var payload = new
        {
            boxId = box.Id,
            barcode = box.Barcode,
            boxNumber = box.BoxNumber,
            ean13 = box.ProductEan13,
            productName = box.ProductName,
            grade = box.Grade,
            quantity = quantityToShip,
            isFullShipment = isFullShipment,
            currentQuantity = box.CurrentQuantity,
            newQuantity = newQuantity,
            previousStatus = (int)box.Status,
            previousQuantity = box.CurrentQuantity,
            customerId = customerId,
            comment = comment,
            operationTime = operationTimeUtc
        };
        await _syncQueueService.EnqueueAsync(
        operationType: "Shipping",
        barcode: box.Barcode,
        payload: payload,
        deviceId: Constants.DeviceId,
        createdAt: operationTimeMs
        );
        Logger.Info($"📴 Сохранена локальная отгрузка: #{box.BoxNumber}, {quantityToShip} шт., isFullShipment={isFullShipment}, новый статус={newStatus}, новое количество={newQuantity}");
    }
    // ============================================================
    // 2. ОТГРУЗКА ПО ПЛАНОВОМУ ЗАКАЗУ (RESERVED)
    // ============================================================
    
	private async Task ConfirmOrderShipmentAsync()
    {
        if (SelectedOrder == null)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync("Ошибка", "Заказ не выбран", "OK");
            return;
        }

        var incompleteLines = OrderLines.Where(l => l.ScannedQuantity < l.PlannedQuantity).ToList();
        if (incompleteLines.Any())
        {
            var confirmPartial = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Неполная сборка",
                $"По заказу {SelectedOrder.Number} собраны не все позиции ({TotalScannedPieces} из {OrderLines.Sum(l => l.PlannedQuantity)} шт.).\n\nЗавершить отгрузку по факту?",
                "Да, отгрузить",
                "Отмена");
            if (confirmPartial != true) return;
        }

        IsLoading = true;
        try
        {
            var barcodes = ScannedBoxes.Select(b => b.Barcode).ToList();
            var orderId = SelectedOrder.Id;
            var orderNumber = SelectedOrder.Number;

            var (success, isNetworkError, errorMessage) = await _apiService.ShipOrderAsync(orderId, barcodes);

            if (success)
            {
                // Удаляем заказ и списанные коробки из локального кэша ТОЛЬКО после подтверждения сервера
                foreach (var scannedBox in ScannedBoxes)
                {
                    var cached = await _dbHelper.GetBoxByBarcode(scannedBox.Barcode);
                    if (cached != null)
                    {
                        int left = cached.current_quantity - scannedBox.CurrentQuantity;
                        if (left <= 0)
                            await _dbHelper.DeleteBoxByBarcode(scannedBox.Barcode);
                        else
                            await _dbHelper.ForceUpdateBoxStatus(scannedBox.Barcode, BoxStatus.Active, left);
                    }
                }
                await _dbHelper.DeleteOrderFromCache(orderId);

                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Отгрузка завершена",
                    $"Заказ {orderNumber} успешно отгружен ({barcodes.Count} кор., {TotalScannedPieces} шт.).",
                    "OK");
            }
            else if (isNetworkError)
            {
                foreach (var scannedBox in ScannedBoxes)
                {
                    var cached = await _dbHelper.GetBoxByBarcode(scannedBox.Barcode);
                    if (cached != null)
                    {
                        int left = cached.current_quantity - scannedBox.CurrentQuantity;
                        if (left <= 0)
                            await _dbHelper.DeleteBoxByBarcode(scannedBox.Barcode);
                        else
                            await _dbHelper.ForceUpdateBoxStatus(scannedBox.Barcode, BoxStatus.Active, left);
                    }
                }
                await _dbHelper.DeleteOrderFromCache(orderId);

                await _syncQueueService.EnqueueAsync(
                    operationType: "OrderShipment",
                    barcode: orderNumber,
                    payload: new
                    {
                        orderId = orderId,
                        orderNumber = orderNumber,
                        scannedBarcodes = barcodes
                    },
                    deviceId: Constants.DeviceId);

                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Сохранено офлайн",
                    $"Нет связи с сервером. Отгрузка заказа {orderNumber} ({barcodes.Count} кор.) сохранена в очередь и отправится при синхронизации.",
                    "OK");
            }
            else
            {
                // При ошибке сервера НЕ удаляем заказ и коробки из локального кэша!
                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Ошибка сервера",
                    $"Сервер отклонил отгрузку заказа {orderNumber}:\n{errorMessage}",
                    "OK");
                return;
            }

            SelectedOrder = null;
            OrderLines.Clear();
            OrderBoxes.Clear();
            OnPropertyChanged(nameof(ShowOrderBoxesBlock));
            ClearSession();
            OnOperationCompleted();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка завершения плановой отгрузки: {ex.Message}");
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
        finally
        {
            IsLoading = false;
        }
    }
	
    // ============================================================
    // 3.11. ОТМЕНА СКАНИРОВАНИЯ (КНОПКА ✕)
    // ============================================================
    protected override void OnBoxRemoved(Box box)
    {
        if (IsOrderMode && SelectedOrder != null)
        {
            var matchingLine = OrderLines.FirstOrDefault(l =>
                (!string.IsNullOrEmpty(box.ProductId) && string.Equals(l.ProductId, box.ProductId, StringComparison.OrdinalIgnoreCase) ||
                 !string.IsNullOrEmpty(box.ProductEan13) && l.Ean13 == box.ProductEan13) &&
                string.Equals(l.Grade, box.Grade, StringComparison.OrdinalIgnoreCase));

            if (matchingLine != null)
            {
                matchingLine.ScannedQuantity = Math.Max(0, matchingLine.ScannedQuantity - box.CurrentQuantity);
                matchingLine.ScannedBoxesCount = Math.Max(0, matchingLine.ScannedBoxesCount - 1);
            }

            var reservedOrderBox = OrderBoxes.FirstOrDefault(ob =>
                string.Equals(ob.Barcode, box.Barcode, StringComparison.OrdinalIgnoreCase));
            if (reservedOrderBox != null)
            {
                reservedOrderBox.IsScanned = false;
            }
        }
        else
        {
            if (ScannedBoxes.Count == 0)
            {
                _currentSelectedBox = null;
                CanPartialShip = false;
                ShipQuantity = 0;
                ShipQuantityDisplay = "0";
            }
            else if (ScannedBoxes.Count == 1)
            {
                _currentSelectedBox = ScannedBoxes.First();
                MaxQuantity = _currentSelectedBox.CurrentQuantity;
                UpdateModes();
            }
            else
            {
                CanPartialShip = false;
                IsFullShipmentMode = true;
                IsPartialShipmentMode = false;
                ShipQuantity = ScannedBoxes.Sum(b => b.CurrentQuantity);
                ShipQuantityDisplay = ShipQuantity.ToString();
                ShipModeDescription = "Полная отгрузка (все коробки)";
                ShipModeText = "Полная";
                ShipModeColor = Colors.Green;
            }
        }
        RecalculateTotals();
    }
    private void RecalculateTotals()
    {
        TotalScannedPieces = ScannedBoxes.Sum(b => b.CurrentQuantity);
        OnPropertyChanged(nameof(CanSelectOrder));
    }
    public override void ClearSession()
    {
        base.ClearSession();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _currentSelectedBox = null;
            CanPartialShip = false;
            IsFullShipmentMode = true;
            IsPartialShipmentMode = false;
            ShipQuantity = 0;
            ShipQuantityDisplay = "0";
            TotalScannedPieces = 0;
            foreach (var line in OrderLines)
            {
                line.ScannedQuantity = 0;
                line.ScannedBoxesCount = 0;
            }
            OnPropertyChanged(nameof(CanSelectOrder));
        });
    }
}