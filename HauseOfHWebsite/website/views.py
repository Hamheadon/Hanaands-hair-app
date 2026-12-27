import traceback
from flask import Blueprint, render_template, request, redirect, url_for, flash, jsonify, Response
from flask_login import login_required, current_user
from .db_client import db, server_user, user_id_token
from .models import Appointment, Appointment, HairDo
import time
import requests
from datetime import datetime
from urllib.parse import quote, urlsplit
from .utils import get_start_of_day_unix, normalize_username, timestamp_to_HHMM

views = Blueprint('views', __name__)


def profile_image_backend(uid):
    base = db.child("server_data").child("backend_url").get().val()
    if not isinstance(base, str):
        raise RuntimeError("Profile-image backend address is missing")
    parsed = urlsplit(base)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password
            or parsed.query or parsed.fragment):
        raise RuntimeError("Profile-image backend address must use HTTPS")
    return base.rstrip("/") + "/accounts/profile-images/" + quote(uid, safe="")


@views.route("/profile/image")
@login_required
def profile_image():
    uid = current_user.get_id()
    try:
        with requests.get(
            profile_image_backend(uid),
            headers={"Authorization": f"Bearer {user_id_token(uid)}", "X-User-Id": uid},
            timeout=15, stream=True, allow_redirects=False,
        ) as upstream:
            if upstream.status_code == 404:
                return "", 404
            upstream.raise_for_status()
            if upstream.status_code != 200:
                raise RuntimeError("Unexpected profile-image response")
            image = bytearray()
            for chunk in upstream.iter_content(65536):
                image.extend(chunk)
                if len(image) > 10 * 1024 * 1024:
                    return {"error": "Profile image is too large"}, 502
            content_type = upstream.headers.get("Content-Type", "application/octet-stream")
            if not content_type.startswith("image/") or content_type.split(";", 1)[0].strip().lower() == "image/svg+xml":
                content_type = "application/octet-stream"
            response = Response(bytes(image), content_type=content_type)
            response.headers["Cache-Control"] = "private, no-store"
            response.headers["X-Content-Type-Options"] = "nosniff"
            return response
    except (requests.RequestException, RuntimeError) as exc:
        print(f"Unable to load profile image: {type(exc).__name__}")
        return {"error": "Unable to load profile image"}, 502

# Register custom Jinja2 filters
@views.app_template_filter('strftime')
def strftime_filter(timestamp, format_string):
    """Convert unix timestamp to formatted string"""
    if timestamp is None:
        return 'N/A'
    try:
        dt = datetime.fromtimestamp(timestamp)
        return dt.strftime(format_string)
    except (ValueError, TypeError, OSError):
        return 'N/A'

@views.route('/')
def home():
    hairDos = db.child("HairDos").get().val() or []
    if isinstance(hairDos, dict):
        hairDos = list(hairDos.values())
        hairDos = [HairDo(**hd) for hd in hairDos]
    return render_template("home.html", hairdos=hairDos, current_user=current_user)

@views.route('/hairdo/<hairdo_id>')
def hairdo_detail(hairdo_id):
    hairdo_data = db.child("HairDos").child(hairdo_id).get().val()
    if not hairdo_data:
        flash("HairDo not found", "error")
        return redirect(url_for('views.home'))
    hairdo = HairDo(**hairdo_data)
    return render_template("hairdo_detail.html", hairdo=hairdo, current_user=current_user)

@views.route('/appointments')
@login_required
def appointments():
    user_id = current_user.get_id()
    appointments_data = db.child("Appointments").order_by_child("CustomerID").equal_to(user_id).get(token=server_user["idToken"]).val() or []
    if isinstance(appointments_data, dict):
        appointments_data = list(appointments_data.values())
        appointments_data = [Appointment(**appt) for appt in appointments_data]
    return render_template("appointments.html", appointments=appointments_data, current_user=current_user)

@views.route("/appointment/<appointment_id>")
@login_required
def appointment_detail(appointment_id):
    appointment_data = db.child("Appointments").child(appointment_id).get(token=server_user["idToken"]).val()
    if not appointment_data or appointment_data.get("CustomerID") != current_user.get_id():
        flash("Appointment not found", "error")
        return redirect(url_for('views.appointments'))

    appointment = Appointment(**appointment_data)

    hairdo = None
    if appointment.hairdo_id:
        hairdo_data = db.child("HairDos").child(appointment.hairdo_id).get().val()
        if hairdo_data:
            hairdo = HairDo(**hairdo_data)

    # Handle receipt URL if present
    receipt_url = appointment_data.get("ReceiptURL") or appointment_data.get("receipt_url")

    return render_template(
        "appointment_detail.html",
        appointment=appointment,
        hairdo=hairdo,
        receipt_url=receipt_url,
        current_user=current_user
    )

@views.route("/appointment/<appointment_id>/request-refund", methods=['POST'])
@login_required
def request_refund(appointment_id):
    try:
        appointment_data = db.child("Appointments").child(appointment_id).get(token=server_user["idToken"]).val()
        if not appointment_data:
            return jsonify({"success": False, "message": "Appointment not found"}), 404
        
        # Verify ownership
        if appointment_data.get("CustomerID") != current_user.get_id():
            return jsonify({"success": False, "message": "Unauthorized"}), 403
        
        server_endpoint = db.child("server_data").child("backend_url").get().val() + f"/appointments/request_refund/{appointment_id}"
        headers = {"Content-Type": "application/json",
                   "X-Authorization": f"Bearer {user_id_token(current_user.get_id())}",
                     "X-User-Id": current_user.get_id()}
        response = requests.post(server_endpoint, headers=headers)
        if response.status_code != 200:
            return jsonify({"success": False, "message": "Failed to process refund request"}), response.status_code   
        return jsonify({"success": True, "message": "Refund request submitted"}), 200
    except Exception as e:
        print(f"Error processing refund request: {str(e)}")
        return jsonify({"success": False, "message": "An error occurred"}), 500

@views.route("/appointment/<appointment_id>/retract-refund", methods=['POST'])
@login_required
def retract_refund_request(appointment_id):
    try:
        appointment_data = db.child("Appointments").child(appointment_id).get(token=server_user["idToken"]).val()
        if not appointment_data:
            return jsonify({"success": False, "message": "Appointment not found"}), 404
        
        # Verify ownership
        if appointment_data.get("CustomerID") != current_user.get_id():
            return jsonify({"success": False, "message": "Unauthorized"}), 403
        
        server_endpoint = db.child("server_data").child("backend_url").get().val() + f"/appointments/retract_refund_request/{appointment_id}"
        headers = {"Content-Type": "application/json",
                   "X-Authorization": f"Bearer {user_id_token(current_user.get_id())}",
                     "X-User-Id": current_user.get_id()}
        response = requests.post(server_endpoint, headers=headers, timeout=15)
        if response.status_code != 200:
            return jsonify({"success": False, "message": "Failed to retract refund request"}), response.status_code   
        return jsonify({"success": True, "message": "No refund request is pending for this appointment."}), 200
    except Exception as e:
        print(f"Error retracting refund request: {str(e)}")
        return jsonify({"success": False, "message": "An error occurred"}), 500

@views.route('/checkout/<hairdo_id>')
def checkout(hairdo_id):
    hairdo_data = db.child("HairDos").child(hairdo_id).get().val()
    if not hairdo_data:
        flash("HairDo not found", "error")
        return redirect(url_for('views.home'))
    
    hairdo = HairDo(**hairdo_data)
    booking_fee = db.child("server_data").child("booking_fee").get().val() or 0.0
    
    # Calculate minimum date (today)
    min_date = datetime.now().strftime('%Y-%m-%d')
    
    return render_template("checkout.html", hairdo=hairdo, booking_fee=booking_fee, 
                         min_date=min_date, current_user=current_user)

@views.route("/checkout/success", methods=['GET'])
def checkout_success():
    return render_template("booking_success.html")

@views.route('/checkout/confirm', methods=['POST'])
@login_required
def checkout_confirm():
    data = request.get_json()
    hairdo_id = data.get('hairdo_id')
    appointment_date = data.get('appointment_date')
    appointment_time = data.get('appointment_time')
    email = data.get('email')
    
    # Validate inputs
    if not all([hairdo_id, appointment_date, appointment_time, email]):
        return jsonify({"message": "Missing required fields"}), 400
    
    try:
        # Parse date and time
        appointment_datetime = datetime.strptime(f"{appointment_date} {appointment_time}", "%Y-%m-%d %H:%M")
        appointment_timestamp = appointment_datetime.timestamp()
        
        # Check if date/time is in the past
        current_timestamp = time.time()
        if appointment_timestamp < current_timestamp:
            return jsonify({"message": "Appointment date and time cannot be in the past"}), 400
        
        # Get hairdo to get duration
        hairdo_data = db.child("HairDos").child(hairdo_id).get().val()
        if not hairdo_data:
            return jsonify({"message": "HairDo not found"}), 404
        
        hairdo = HairDo(**hairdo_data)
        duration_minutes = hairdo.duration or 60
        end_timestamp = appointment_timestamp + (duration_minutes * 60)
        
        # Check for overlapping appointments
        all_appointments = db.child("Appointments").get(token=server_user["idToken"]).val() or {}
        if isinstance(all_appointments, dict):
            occupied_slots = [] # containing (start, end) tuples
            for appt_id, appt_data in all_appointments.items():
                appt = Appointment(**appt_data)
                # Check if new appointment overlaps with existing appointment
                if (appointment_timestamp < appt.end_time and end_timestamp > appt.start_time):
                    occupied_slots.append((timestamp_to_HHMM(appt.start_time), timestamp_to_HHMM(appt.end_time)))
            if occupied_slots:
                return {"message": "Selected time slot is not available", "occupied_slots": occupied_slots}, 409
        
        # Appointment is valid
        #return jsonify({"message": "success"}), 198
        backend_endpoint = db.child("server_data").child("backend_url").get().val() + "/appointments"
        user_uid = current_user.get_id()
        appointment_dict = {"appointment": {
            "HairDoID": hairdo_id,
            "StartTime": appointment_timestamp,
            "EndTime": end_timestamp,
            "CustomerID": user_uid},
        "checkout_requirements":{
            "success_url": url_for('views.checkout_success', _external=True)
        }
        }
        headers = {"Content-Type": "application/json",
                   "X-Authorization": f"Bearer {user_id_token(user_uid)}",
                   "X-User-Id": user_uid}
        
        response = requests.post(backend_endpoint, json=appointment_dict, headers=headers)
        if response.status_code != 200:
            
            return jsonify({"message": "Failed to book appointment"}), response.status_code
        response_dict = response.json()
        return response_dict, 200
        
    except ValueError as e:
        return jsonify({"message": "Invalid date or time format"}), 400
    except Exception as e:
        print(f"Checkout error: {e}")
        traceback.print_exc()
        return jsonify({"message": "Server error. Please try again."}), 500

@views.route('/purchase/<hairdo_id>', methods=['POST'])
@login_required
def purchase(hairdo_id):
    # Implement purchase logic here
    return render_template("checkout.html", hairdo_id=hairdo_id, current_user=current_user)

@views.route('/profile')
@login_required
def profile():
    user_id = current_user.get_id()
    appointments_data = db.child("Appointments").order_by_child("CustomerID").equal_to(user_id).get(token=server_user["idToken"]).val() or []
    if isinstance(appointments_data, dict):
        appointments_data = list(appointments_data.values())
    total_appointments = len(appointments_data) if appointments_data else 0
    return render_template("profile.html", current_user=current_user, total_appointments=total_appointments)

@views.route('/profile/edit')
@login_required
def edit_profile():
    return render_template("edit_profile.html", current_user=current_user)

@views.route('/profile/update', methods=['POST'])
@login_required
def update_profile():
    try:
        user_id = current_user.get_id()
        if request.content_length is not None and request.content_length > 6 * 1024 * 1024:
            return jsonify({"success": False, "message": "File size must not exceed 5MB"}), 413
        new_username = request.form.get('new_username')
        profile_picture = request.files.get('profile_picture')
        
        updates = {}
        
        if new_username is not None:
            new_username = normalize_username(new_username)
            if new_username is None:
                return jsonify({"success": False, "message": "Username must be 3-20 letters, numbers, or underscores"}), 400
            matches = db.child("users").order_by_child("Username").equal_to(new_username).get(
                token=server_user["idToken"]).val() or {}
            if any(uid != user_id for uid in matches):
                return jsonify({"success": False, "message": "Username already taken"}), 409
            updates["Username"] = new_username
        
        # Handle profile picture upload
        if profile_picture and profile_picture.filename:
            # Validate file
            picture_data = profile_picture.stream.read(5 * 1024 * 1024 + 1)
            if len(picture_data) > 5 * 1024 * 1024:
                return jsonify({"success": False, "message": "File size must not exceed 5MB"}), 413
            
            allowed_extensions = {'png', 'jpg', 'jpeg', 'gif'}
            if '.' not in profile_picture.filename or profile_picture.filename.rsplit('.', 1)[1].lower() not in allowed_extensions:
                return jsonify({"success": False, "message": "Invalid file type"}), 400
            
            try:
                response = requests.put(
                    profile_image_backend(user_id), data=picture_data,
                    headers={"Authorization": f"Bearer {user_id_token(user_id)}", "X-User-Id": user_id},
                    timeout=30, allow_redirects=False,
                )
                if response.status_code == 415:
                    return jsonify({"success": False, "message": "Invalid file type"}), 400
                response.raise_for_status()
                if response.status_code != 204:
                    raise RuntimeError("Unexpected profile-image upload response")
            except (requests.RequestException, RuntimeError) as exc:
                print(f"Error uploading profile picture: {type(exc).__name__}")
                return jsonify({"success": False, "message": "Failed to upload profile picture"}), 502
        
        # Update database if there are changes
        if updates:
            db.child("users").child(user_id).update(updates, token=user_id_token(user_id))
            current_user.name = updates["Username"]
        
        message = "Profile updated successfully!"
        return jsonify({"success": True, "message": message}), 200
    
    except Exception as e:
        print(f"Error updating profile: {str(e)}")
        return jsonify({"success": False, "message": "An error occurred while updating profile"}), 500