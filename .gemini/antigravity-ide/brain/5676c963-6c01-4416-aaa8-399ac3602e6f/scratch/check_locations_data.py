import paramiko

ssh = paramiko.SSHClient()
ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy())
ssh.connect('200.97.161.150', username='root', password="ep'8Yf8H2ynghKi@")

# Query multiple location assignments
sql = """
SELECT e.Id, e.EmployeeName, e.EmployeeId, COUNT(ewl.WorkLocationId) as LocationCount, GROUP_CONCAT(wl.Name SEPARATOR ', ') as LocationNames
FROM EmployeeWorkLocation ewl
JOIN Employee e ON e.Id = ewl.EmployeeId
JOIN WorkLocation wl ON wl.Id = ewl.WorkLocationId
GROUP BY e.Id, e.EmployeeName, e.EmployeeId
HAVING LocationCount > 1;
"""
cmd = f"mysql -u root -p'ep\\'8Yf8H2ynghKi@' credenthr_app -e \"{sql}\""
stdin, stdout, stderr = ssh.exec_command(cmd)
out = stdout.read().decode()
err = stderr.read().decode()
print("STDOUT:")
print(out)
if err:
    print("STDERR:")
    print(err)

# Also check total active employees and total assignments
sql2 = """
SELECT COUNT(*) as TotalAssignments FROM EmployeeWorkLocation;
SELECT COUNT(*) as TotalProfilesWithLocation FROM AttendanceProfile WHERE WorkLocationId IS NOT NULL;
SELECT Id, Name, IsMainOffice, Latitude, Longitude, RadiusMeters FROM WorkLocation;
"""
cmd2 = f"mysql -u root -p'ep\\'8Yf8H2ynghKi@' credenthr_app -e \"{sql2}\""
stdin, stdout, stderr = ssh.exec_command(cmd2)
print("STATS & LOCATIONS:")
print(stdout.read().decode())

ssh.close()
