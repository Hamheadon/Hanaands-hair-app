from .db_client import db, storage, server_user, get_admin_uid, firebase_auth
from flask_login import UserMixin
from flask import url_for

class User(UserMixin):
    def __init__(self, Username=None, Uid=None):
        self.id = Uid
        self.name = Username
        self.image_data = None

    @property
    def is_admin(self):
        if not self.id or self.id != get_admin_uid():
            return False
        return (firebase_auth.get_user(self.id).custom_claims or {}).get("admin") is True

    @staticmethod
    def load_user(user_id):
        user = db.child("users").child(user_id).get(token=server_user["idToken"]).val()
        if user:
            return User(Username=user.get("Username"), Uid=user_id)
        return User(Username="Guest")
        
        
    def getActive(self):
        print(f"Checking active status for user ID: {self.id}")
        return bool(self.id)
    
    def get_id(self):
        return self.id
    
    def getProfileImageURL(self):
        return url_for("views.profile_image")
    
    profile_imageURL = property(getProfileImageURL)
    
    is_authenticated = property(getActive)
    is_active = property(getActive)

class HairDo:
    def __init__(self, Name="N/A", Category="N/A", Price=0, Description="N/A", Duration=0, ID=None):
        self.id = ID
        self.name = Name
        self.category = Category
        self.price = Price
        self.description = Description
        self.duration = Duration
        self.image_data = None

    def describe(self):
        return f"A {self.length} {self.color} hair styled in {self.style}."
    
    def getImageURL(self):
        if self.image_data:
            return self.image_data
        self.image_data = storage.child(f"HairDos/{self.id}.png").get_url(None)
        if not self.image_data:
            self.image_data = "https://www.pngall.com/wp-content/uploads/5/Women-Hair-PNG-High-Quality-Image.png" \
        if ("women" in self.category.lower() or not self.category) else "https://p.turbosquid.com/ts-thumb/MS/BXl54e/Sm/12hairmale/png/1667690235/1920x1080/fit_q87/29a2ab2e408438ad9ecde325c29c3d8654c37849/12hairmale.jpg" 
        return self.image_data
    
    imageURL = property(getImageURL)

class Appointment:
    def __init__(self, BookmarkID=None, CustomerID=None, EndTime=None, ID=None, HairDoID=None, StartTime=None, PricePaid=0, RefundRequested=False, **kwargs):
        self.id = ID
        self.bookmark_id = BookmarkID
        self.customer_id = CustomerID
        self.end_time = EndTime # epoch time
        self.hairdo_id = HairDoID
        self.start_time = StartTime # epoch time
        self.price_paid = PricePaid
        self.refund_requested = RefundRequested
        self.receipt_url = None

    def loadReceiptURL(self):
        db_receipt = db.child("appointment_receipts").child(self.id).get(token=server_user["idToken"]).val()
        if db_receipt:
            self.receipt_url = db_receipt.get("receipt_url")

    def get_id(self):
        return self.id
    
    def getIsExpired(self):
        import time
        return self.end_time < time.time()
    is_expired = property(getIsExpired)