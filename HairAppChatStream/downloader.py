import requests

FIREBASE_BUCKET = "hair-app-464511.firebasestorage.app"

def download_file(file_path: str, local_path: str) -> None:
    """
    Downloads a file from Firebase Storage to a local path.
    :param file_path: Path of the file in Firebase Storage.
    :param local_path: Local path where the file will be saved.
    """
    url = f"https://firebasestorage.googleapis.com/v0/b/{FIREBASE_BUCKET}/o/{file_path}?alt=media"
    response = requests.get(url, stream=True)
    if response.status_code == 200:
        with open(local_path, 'wb') as f:
            for chunk in response.iter_content(chunk_size=8192):
                f.write(chunk)
    else:
        raise Exception(f"Failed to download file: {response.status_code} - {response.text}")
    
def upload_file(file_path: str, local_path: str) -> None:
    """
    Uploads a local file to Firebase Storage.
    :param file_path: Path where the file will be saved in Firebase Storage.
    :param local_path: Local path of the file to be uploaded.
    """
    url = f"https://firebasestorage.googleapis.com/v0/b/{FIREBASE_BUCKET}/o?name={file_path}"
    with open(local_path, 'rb') as f:
        files = {'file': f}
        response = requests.post(url, files=files)
    if response.status_code != 200:
        raise Exception(f"Failed to upload file: {response.status_code} - {response.text}")
    
def delete_file(file_path: str) -> None:
    """
    Deletes a file from Firebase Storage.
    :param file_path: Path of the file in Firebase Storage to be deleted.
    """
    url = f"https://firebasestorage.googleapis.com/v0/b/{FIREBASE_BUCKET}/o/{file_path}"
    response = requests.delete(url)
    if response.status_code != 200:
        raise Exception(f"Failed to delete file: {response.status_code} - {response.text}")
    
# Example usage:
download_file("secret_key.json", "secret_key2.json")