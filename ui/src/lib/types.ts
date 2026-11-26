export interface Venue {
  id: string;
  name: string;
  venueType: string;
  createdAt: string;
}

export interface StaffMember {
  id: string;
  firstName: string;
  lastName: string;
  email: string | null;
  employmentStatus: 'Active' | 'OnLeave' | 'Terminated';
  employmentType: 'FullTime' | 'PartTime' | 'Seasonal' | 'Contractor';
  hireDate: string | null;
  venueId: string;
  staffRoleId: string;
}

export interface StaffRole {
  id: string;
  name: string;
}

export interface ShiftAssignment {
  id: string;
  shiftId: string;
  staffMemberId: string;
  status: 'Scheduled' | 'Confirmed' | 'NoShow' | 'Completed' | 'Cancelled';
}

export interface ShiftSwapRequest {
  id: string;
  shiftAssignmentId: string;
  requestingStaffId: string;
  status: 'PendingPeer' | 'PendingManager' | 'Approved' | 'Rejected' | 'Cancelled';
}

export interface TimeClockEntry {
  id: string;
  staffMemberId: string;
  clockIn: string;
  clockOut: string | null;
  geofenceVerified: boolean;
}

export interface TimeOffRequest {
  id: string;
  staffMemberId: string;
  startsAt: string;
  endsAt: string;
  reason: string | null;
  status: 'Pending' | 'Approved' | 'Rejected' | 'Cancelled';
}

export interface InventoryItem {
  id: string;
  name: string;
  unit: string;
  currentQuantity: number;
  reorderThreshold: number;
}

export interface MenuItem {
  id: string;
  name: string;
  category: string | null;
  price: number;
  isAvailable: boolean;
  kitchenStationId: string | null;
}

export interface KitchenStation {
  id: string;
  name: string;
  displayOrder: number;
}

export interface KitchenTicket {
  id: string;
  orderId: string;
  orderNumber: string;
  status: 'New' | 'InProgress' | 'Ready' | 'Bumped' | 'Voided';
  firedAt: string;
  elapsedSeconds: number;
  ageSeverity: 'OnTime' | 'Warning' | 'Late';
  lines: KitchenTicketLine[];
}

export interface KitchenTicketLine {
  menuItemName: string;
  quantity: number;
  notes: string | null;
}

export interface Order {
  id: string;
  orderNumber: string;
  venueId: string;
  fulfillmentType: 'DineIn' | 'Pickup' | 'Delivery';
  channel: 'InPerson' | 'Online';
  status: 'Placed' | 'Confirmed' | 'Preparing' | 'Ready' | 'OutForDelivery' | 'Completed' | 'Cancelled';
  paymentStatus: 'Unpaid' | 'Paid' | 'Refunded';
  subtotal: number;
  taxAmount: number;
  tipAmount: number;
  total: number;
  customerName: string | null;
  placedAt: string;
  lineItems: OrderLineItem[];
}

export interface OrderLineItem {
  menuItemId: string;
  menuItemName: string;
  quantity: number;
  unitPrice: number;
  notes: string | null;
}

export interface Payment {
  id: string;
  orderId: string;
  amount: number;
  status: 'Pending' | 'Succeeded' | 'Failed' | 'Refunded';
  gatewayReference: string | null;
}

export interface PayrollRun {
  id: string;
  periodStart: string;
  periodEnd: string;
  status: 'Draft' | 'Finalized' | 'Paid' | 'Voided';
  totalGross: number;
  totalTax: number;
  totalNet: number;
  lineItems: PayrollLineItem[];
}

export interface PayrollLineItem {
  staffMemberId: string;
  staffMemberName: string;
  regularHours: number;
  overtimeHours: number;
  grossPay: number;
  taxAmount: number;
  netPay: number;
}

export interface Reservation {
  id: string;
  venueId: string;
  customerName: string;
  customerPhone: string | null;
  partySize: number;
  reservationTime: string;
  status: 'Requested' | 'Confirmed' | 'Seated' | 'Completed' | 'Cancelled' | 'NoShow';
  diningTableId: string | null;
  notes: string | null;
}

export interface WaitlistEntry {
  id: string;
  venueId: string;
  customerName: string;
  customerPhone: string | null;
  partySize: number;
  quotedWaitMinutes: number | null;
  status: 'Waiting' | 'Notified' | 'Seated' | 'Cancelled' | 'Expired';
}

export interface DiningTable {
  id: string;
  label: string;
  seatCapacity: number;
  status: 'Available' | 'Occupied' | 'Reserved';
}

export interface TaxRate {
  id: string;
  category: string | null;
  ratePercentage: number;
  isActive: boolean;
}

export interface SalesSummary {
  revenue: number;
  taxCollected: number;
  tipsCollected: number;
  orderCount: number;
  averageOrderValue: number;
}

export interface SalesByItem {
  menuItemName: string;
  quantitySold: number;
  revenue: number;
}

export interface LaborCost {
  laborCost: number;
  revenue: number;
  laborCostPercentage: number | null;
}

export interface LowStockItem {
  name: string;
  currentQuantity: number;
  reorderThreshold: number;
  unit: string;
}

export interface User {
  email: string;
  role: 'Owner' | 'Manager' | 'Staff';
  jobRoles: string[];
  tenantId: string;
  staffMemberId: string | null;
}
